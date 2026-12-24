using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A variable's row says where its value comes from after the dots, and its ⋯ menu changes the item, opens it or takes it out of the stage.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class VariableSourceTests
{
    private static readonly EntryName _resend = new("services", "Resend");
    private static readonly EntryName _backup = new("services", "Resend backup");

    [Fact]
    public Task Each_row_names_its_source_once_and_a_typed_value_names_none() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-source-", Seed);
        var project = shell.OpenProject();

        Assert.Equal("Resend", Row(project, "RESEND_API_KEY").Source);
        Assert.Equal("Resend \u203a RESEND_API_KEY", Row(project, "MAIL_KEY").Source);
        Assert.Empty(Row(project, "PORT").Source);
        Assert.False(Row(project, "PORT").HasMenu);
        project.SelectedProfile = "prod";
        shell.Settle();
        var clash = Row(project, "RESEND_API_KEY");
        Assert.Equal("2 items hold it with different values", clash.Source);
        Assert.True(clash.NeedsPick);
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == clash.Source && text.Classes.Contains("warn"));
    });

    [Fact]
    public Task The_menu_offers_only_what_the_row_can_do_and_opens_the_item() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-menu-", Seed);
        var project = shell.OpenProject();

        Assert.Equal(["Open Resend", "Take out of this stage"], Offered(shell, "RESEND_API_KEY"));
        Assert.Equal(["Open Resend"], Offered(shell, "MAIL_KEY"));
        project.SelectedProfile = "prod";
        shell.Settle();
        Assert.Equal(["Change which item"], Offered(shell, "RESEND_API_KEY"));

        project.SelectedProfile = "dev";
        shell.Settle();
        Row(project, "MAIL_KEY").Open!.Execute(null);
        shell.Settle();
        Assert.Equal("Resend", Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail?.Title);
    });

    /// <summary>The row's Reveal, Copy and ⋯ stand 4 apart, as an item's do, and stay where they are while Reveal says Hide.</summary>
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(720, 520)]
    public Task The_rows_buttons_stand_4_apart_and_keep_their_places_while_the_value_shows(double width, double height) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-buttons-", Seed);
        shell.OpenProject();
        (shell.Window.Width, shell.Window.Height) = (width, height);
        shell.Settle();
        var value = shell.Window.GetVisualDescendants().OfType<CopyableValue>().Single(found => found is { Name: "CopyVariable", IsEffectivelyVisible: true, Subject: "RESEND_API_KEY" });
        var masked = Drawn();
        value.RevealToggle.Toggle();
        var shown = Drawn();

        Assert.Equal(masked, shown);
        Assert.All(masked.Zip(masked.Skip(1)), pair => Assert.Equal(4, pair.Second.X - pair.First.Right, 0.5));

        Rect[] Drawn()
        {
            shell.Hover(value);
            shell.Frame();
            var more = value.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "VariableMore");
            return [.. new[] { value.RevealToggle, value.CopyButton, more }.Select(button => new Rect(button.TranslatePoint(default, shell.Window)!.Value, button.Bounds.Size))];
        }
    });

    [Fact]
    public Task Taking_an_item_out_happens_at_once_and_undo_puts_it_back() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-", Seed);
        var project = shell.OpenProject();

        await TakeOut(project);
        shell.Settle();

        Assert.Equal(["env:billing:prod"], Tags(shell.Session));
        Assert.DoesNotContain(project.Rows, row => row.Key == "RESEND_API_KEY" && row.HasValue);
        var toast = shell.Shell.Toasts.Shown.Single(shown => shown.Message == "Took Resend out of dev. The item and its fields stay.");
        toast.ActCommand.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.Equal(["env:billing", "env:billing:prod"], Tags(shell.Session).Order(StringComparer.Ordinal));
        Assert.True(Row(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!, "RESEND_API_KEY").HasValue);
        using var reopened = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Contains("env:billing", reopened.Tags(_resend)!);
    });

    /// <summary>An item taken out on purpose is no change made in another app, so the project's record says nothing of it.</summary>
    [Fact]
    public Task Taking_an_item_out_of_a_project_with_a_record_shows_no_unmatched_notice() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-record-", vault =>
        {
            Seed(vault);
            Assert.True(vault.RemoveTags(_resend, ["env:billing:prod"]));
            Assert.True(ProjectRecords.Ensure(vault, "billing").Changed);
        });
        var project = shell.OpenProject();
        Assert.Null(project.RecordNotice);

        await TakeOut(project);
        shell.Settle();

        Assert.Empty(Tags(shell.Session));
        Assert.Null(project.RecordNotice);
    });

    /// <summary>Taken out of its last protected stage, an item says what that changes for agents, and Undo protects it again.</summary>
    [Fact]
    public Task Taken_out_of_its_last_protected_stage_the_toast_says_what_agents_may_do() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-protected-", SeedWithoutClash);
        var project = shell.OpenProject();
        project.SelectedProfile = "prod";

        await TakeOut(project);
        shell.Settle();

        Assert.False(EnvProfileNames.RequiresLiveApproval(Tags(shell.Session)));
        var toast = shell.Shell.Toasts.Shown.Single(shown => shown.Message == "Took Resend out of prod. Agents may no longer have to ask for it.");
        toast.ActCommand.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.True(EnvProfileNames.RequiresLiveApproval(Tags(shell.Session)));
    });

    /// <summary>The notice outlasts Projects, so its Undo pressed over the item's own page shows there too, in its project line and the sidebar's count.</summary>
    [Fact]
    public Task Undo_pressed_over_the_items_page_shows_on_that_page() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-page-", Seed);
        var project = shell.OpenProject();
        var count = shell.Shell.ProjectRowNamed("billing")!.CountText;
        await TakeOut(project);
        shell.Settle();
        shell.Shell.OpenEntry(_resend with { Uuid = shell.Session.Unlocked!.EntryUuid(_resend) }, shell.Session);
        shell.Settle();
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        Assert.Equal(["billing \u203a prod"], Lines(items));

        shell.Shell.Toasts.Shown.Single(shown => shown.Message.StartsWith("Took Resend", StringComparison.Ordinal)).ActCommand.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.Same(items, shell.Shell.Content);
        Assert.Equal(2, items.Detail!.Environments.Count);
        Assert.Equal(count, shell.Shell.ProjectRowNamed("billing")!.CountText);

        static List<string> Lines(EntriesViewModel items) => [.. items.Detail!.ProjectLines.OfType<EnvironmentRow>().Select(line => line.Stage)];
    });

    /// <summary>An Undo no save could write changes nothing, says so and leaves the item out, so a later save can't put it back.</summary>
    [Fact]
    public Task An_undo_that_cant_be_saved_leaves_the_item_out() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-undo-fails-", Seed);
        await TakeOut(shell.OpenProject());
        shell.Settle();
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        shell.Shell.Toasts.Shown.Single(shown => shown.Message.StartsWith("Took Resend", StringComparison.Ordinal)).ActCommand.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.Equal(["env:billing:prod"], Tags(shell.Session));
        Assert.Contains(shell.Shell.Toasts.Shown, shown => shown.Tone == ToastTone.Warning);
    });

    /// <summary>An item another protected stage still holds is asked about as before, so the toast says nothing of agents.</summary>
    [Fact]
    public Task Still_protected_elsewhere_the_toast_says_nothing_of_agents() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-still-", vault =>
        {
            SeedWithoutClash(vault);
            Assert.True(vault.AddTag(_resend, "env:shop:prod"));
        });
        var project = shell.OpenProject();
        project.SelectedProfile = "prod";

        await TakeOut(project);
        shell.Settle();

        Assert.Contains(shell.Shell.Toasts.Shown, shown => shown.Message == "Took Resend out of prod. The item and its fields stay.");
    });

    [Fact]
    public Task Undo_after_the_item_is_gone_says_so_and_makes_nothing() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-gone-", Seed);
        await TakeOut(shell.OpenProject());
        var toast = shell.Shell.Toasts.Shown.Single(shown => shown.HasOffer);
        Assert.Equal(WriteOutcome.Saved, shell.Session.Write(vault => vault.RemoveEntry(_resend), removed => removed != DeletionOutcome.NothingMatched).Outcome);

        toast.ActCommand.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.Contains(shell.Shell.Toasts.Shown, shown => shown.Message == "Resend changed since, so nothing was undone.");
        Assert.Null(shell.Session.Read(vault => vault.Tags(_resend), []));
    });

    [Fact]
    public Task A_failed_save_leaves_the_item_in_the_stage() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-take-out-fails-", Seed);
        var project = shell.OpenProject();
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        await TakeOut(project);
        shell.Settle();

        Assert.Equal(["env:billing", "env:billing:prod"], Tags(shell.Session).Order(StringComparer.Ordinal));
        Assert.True(Row(project, "RESEND_API_KEY").HasValue);
        Assert.NotNull(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error);
        Assert.DoesNotContain(shell.Shell.Toasts.Shown, shown => shown.HasOffer);
    });

    [Fact]
    public Task Two_vaults_keep_apart_and_a_lock_before_undo_writes_nothing() => ImportWithTwoVaultsTests.WithAcmeInView(async (shell, acme, _) =>
    {
        foreach (var session in (AppVaultSession[])[shell.Session, acme.Session])
        {
            Assert.Equal(WriteOutcome.Saved, session.Write(vault => { Seed(vault); return true; }, changed => changed).Outcome);
        }

        var project = shell.OpenProject();
        await TakeOut(project);
        shell.Settle();
        Assert.Equal(["env:billing:prod"], Tags(acme.Session));
        Assert.Equal(2, Tags(shell.Session).Count);

        var toast = shell.Shell.Toasts.Shown.Single(shown => shown.HasOffer);
        var path = acme.Session.VaultPath!;
        shell.Shell.Vaults!.LockAlone(acme);
        shell.Shell.CountWhenAVaultChanged();
        shell.Settle();
        toast.ActCommand.Execute(null);
        shell.Settle();

        Assert.Equal(2, Tags(shell.Session).Count);
        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal(["env:billing:prod"], reopened.Tags(_resend));
    });

    private static Task TakeOut(EnvProjectViewModel project) => Row(project, "RESEND_API_KEY").TakeOut!.ExecuteAsync(null);

    private static EnvKeyRow Row(EnvProjectViewModel project, string key) => project.Rows.Single(row => row.Key == key);

    private static List<string> Offered(RenderedShell shell, string key)
    {
        shell.Settle();
        var button = shell.Window.GetVisualDescendants().OfType<VariableMenu>().Single(menu => menu.IsVisible && menu.DataContext is EnvKeyRow row && row.Key == key).FindControl<Button>("VariableMore")!;
        Assert.Equal($"More actions for {key}", Avalonia.Automation.AutomationProperties.GetName(button));
        var menu = Assert.IsType<ButtonMenu>(button.Flyout);
        menu.ShowAt(button);
        shell.Settle();
        var offered = menu.Items.OfType<MenuItem>().Where(item => item.IsVisible).Select(item => $"{item.Header}").ToList();
        menu.Hide();
        shell.Settle();
        return offered;
    }

    private static List<string> Tags(AppVaultSession session) => session.Read(vault => vault.Tags(_resend)?.ToList() ?? [], []);

    private static void SeedWithoutClash(Vault vault)
    {
        Seed(vault);
        Assert.True(vault.RemoveTags(_backup, ["env:billing:prod"]));
    }

    private static void Seed(Vault vault)
    {
        foreach (var (name, value) in ((EntryName, string)[])[(_resend, "re_1"), (_backup, "re_2")])
        {
            vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title });
            Assert.True(vault.SetFields(name, [new FieldWrite("RESEND_API_KEY", value)]));
            Assert.True(vault.AddTag(name, "env:billing:prod"));
        }

        Assert.True(vault.AddTag(_resend, "env:billing"));
        ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");
        ProjectVariables.Set(vault, "billing", "dev", "MAIL_KEY", "kp:///services/Resend#RESEND_API_KEY");
    }
}
