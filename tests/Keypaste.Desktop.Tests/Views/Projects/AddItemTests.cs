using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Add an item opens a search at the button pressed, and the item chosen joins the stage at once with Undo.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class AddItemTests
{
    private static readonly EntryName _resend = new("services", "Resend");

    [Fact]
    public Task The_search_takes_the_keyboard_and_return_adds_the_match_naming_its_variables() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-add-item-", Seed);
        var project = shell.OpenProject();
        project.BeginAddEntryToStageCommand.Press();
        shell.Settle();

        var popup = Popover(shell);
        Assert.True(popup.IsOpen);
        Assert.Same(shell.Named<Button>("ProjectMore"), popup.PlacementTarget);
        Assert.Contains(popup.Child!.GetVisualDescendants().OfType<TextBox>(), input => input.IsFocused);
        Assert.Contains(popup.Child!.GetVisualDescendants().OfType<Button>(), row => AutomationProperties.GetName(row) == "Resend, in prod");
        Assert.Contains(popup.Child!.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Tag an item from your vault into dev");

        project.EntryFilter = "rese";
        project.AddFirstMatchCommand.Press();
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.False(popup.IsOpen);
        Assert.True(shell.Named<Button>("ProjectMore").IsFocused, "the search closed and left the keyboard on nothing");
        Assert.Equal(["env:billing", "env:billing:prod"], Tags(shell.Session).Order(StringComparer.Ordinal));
        var toast = shell.Shell.Toasts.Shown.Single(shown => shown.Message == "Added Resend to dev: RESEND_API_KEY.");
        toast.ActCommand.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();
        Assert.Equal(["env:billing:prod"], Tags(shell.Session));
        using var reopened = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(["env:billing:prod"], reopened.Tags(_resend));
    });

    [Fact]
    public Task From_a_stages_items_it_opens_at_that_stages_button_and_goes_back_to_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-add-item-page-", Seed);
        var project = shell.OpenProject();
        project.ShowItemsCommand.Press();
        shell.Settle();
        var add = shell.Window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == "Add an item to staging");

        shell.Tap(add);
        shell.Settle();
        Assert.Same(add, Popover(shell).PlacementTarget);
        Assert.Equal("Tag an item from your vault into staging", project.AddEntryTitle);
        project.CancelAddEntryCommand.Press();
        shell.Settle();

        Assert.True(add.IsFocused);
        Assert.Same(shell.Named<Button>("ProjectMore"), Popover(shell).PlacementTarget);
        Assert.True(project.ShowingItems);
    });

    /// <summary>An item's variables read in the monospace's own size, as every machine name in a row does, and the words for none in the text's.</summary>
    [Fact]
    public Task A_stages_items_name_their_variables_at_the_machine_name_size() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-stage-items-size-", vault =>
        {
            Seed(vault);
            vault.AddEntry(new VaultEntry { Title = "Empty" });
            Assert.True(vault.AddTag(new EntryName(string.Empty, "Empty"), "env:billing:prod"));
        });
        shell.OpenProject().ShowItemsCommand.Press();
        shell.Settle();

        Assert.Equal(12.5, Fields("Resend").FontSize);
        Assert.Equal(13, Fields("Empty").FontSize);

        TextBlock Fields(string item) => shell.Window.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text is { IsEffectivelyVisible: true, DataContext: EnvMemberRow row } && row.Entry.Title == item && text.Text == row.KeysText);
    });

    [Fact]
    public Task A_failed_save_leaves_the_item_out_of_the_stage() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-add-item-fails-", Seed);
        var project = shell.OpenProject();
        project.BeginAddEntryToStageCommand.Press();
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        await project.AddItemCommand.ExecuteAsync(Resend(project));
        shell.Settle();

        Assert.Equal(["env:billing:prod"], Tags(shell.Session));
        Assert.NotNull(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error);
        Assert.DoesNotContain(shell.Shell.Toasts.Shown, shown => shown.HasOffer);
    });

    [Fact]
    public Task Two_vaults_keep_apart_and_a_lock_before_choosing_writes_nothing() => ImportWithTwoVaultsTests.WithAcmeInView(async (shell, acme, _) =>
    {
        foreach (var session in (AppVaultSession[])[shell.Session, acme.Session])
        {
            Assert.Equal(WriteOutcome.Saved, session.Write(vault => { Seed(vault); return true; }, changed => changed).Outcome);
        }

        var project = shell.OpenProject();
        project.BeginAddEntryToStageCommand.Press();
        await project.AddItemCommand.ExecuteAsync(Resend(project));
        shell.Settle();
        Assert.Equal(2, Tags(acme.Session).Count);
        Assert.Equal(["env:billing:prod"], Tags(shell.Session));

        project.SelectedProfile = "staging";
        project.BeginAddEntryToStageCommand.Press();
        var chosen = Resend(project);
        var path = acme.Session.VaultPath!;
        shell.Shell.Vaults!.LockAlone(acme);
        shell.Shell.CountWhenAVaultChanged();
        shell.Settle();
        await project.AddItemCommand.ExecuteAsync(chosen);

        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal(["env:billing", "env:billing:prod"], reopened.Tags(_resend)!.Order(StringComparer.Ordinal));
    });

    /// <summary>Another project's own variable is reached there, and taking it here would share its value unseen; this project's own are offered to its other stages.</summary>
    [Fact]
    public Task Another_projects_own_variables_are_left_out() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-add-item-own-", vault =>
        {
            Seed(vault);
            Assert.Null(new EnvStore(vault).Set("website", "dev", "SITE_KEY", "s").Refusal);
            Assert.Null(new EnvStore(vault).Set("website", "dev", "SHARED_KEY", "s").Refusal);
            Assert.True(vault.AddTag(new EntryName("env/website", "SHARED_KEY"), "env:billing:staging"));
            Assert.Null(new EnvStore(vault).Set("billing", "staging", "OWN_KEY", "s").Refusal);
        });
        var project = shell.OpenProject();

        project.BeginAddEntryToStageCommand.Press();

        var offered = project.EntryCandidates.Select(candidate => candidate.Entry.Title).ToList();
        Assert.DoesNotContain("SITE_KEY", offered);
        Assert.Contains("SHARED_KEY", offered);
        Assert.Contains("OWN_KEY", offered);
        Assert.Contains("Resend", offered);
    });

    private static Popup Popover(RenderedShell shell) => shell.Window.GetVisualDescendants().OfType<Popup>().Single(popup => popup.Name == "AddItemPopover");

    private static EnvEntryCandidate Resend(EnvProjectViewModel project) => project.EntryCandidates.Single(candidate => candidate.Entry == _resend);

    private static List<string> Tags(AppVaultSession session) => session.Read(vault => vault.Tags(_resend)?.ToList() ?? [], []);

    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { GroupPath = _resend.GroupPath, Title = _resend.Title });
        Assert.True(vault.SetFields(_resend, [new FieldWrite("RESEND_API_KEY", "re_1")]));
        Assert.True(vault.AddTag(_resend, "env:billing:prod"));
        ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");
        ProjectVariables.Set(vault, "billing", "staging", "PORT", "81");
    }
}
