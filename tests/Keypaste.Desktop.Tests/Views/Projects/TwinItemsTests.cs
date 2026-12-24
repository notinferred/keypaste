using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Two items of one name in one group, as another KeePass app's duplicate leaves them, open with their project and are each changed as themselves.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class TwinItemsTests
{
    private static readonly EntryName _stripe = new("services", "Stripe");

    [Fact]
    public Task Their_project_opens_with_both_and_each_row_opens_its_own_item() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-twins-open-", Seed);
        var project = shell.OpenProject();
        project.SelectedProfile = "prod";
        shell.Settle();

        Assert.Equal(["HOME_KEY", "LINKED_ONE", "LINKED_TWO", "TWIN_KEY"], project.Rows.Where(row => row.HasValue).Select(row => row.Key));
        Assert.Null(project.RecordNotice);

        foreach (var key in (string[])["LINKED_ONE", "LINKED_TWO"])
        {
            Assert.Equal(Holding(shell.Session, key).Uuid, project.Rows.Single(row => row.Key == key).Variable!.Source.HeldBy.Uuid);
        }

        Assert.Equal("5", shell.Shell.ProjectRowNamed("billing")!.CountText);
        var two = project.Rows.Single(row => row.Key == "LINKED_TWO");
        Assert.Equal("sk", project.Reveal(two.Variable!));

        two.Open!.Execute(null);
        shell.Settle();
        Assert.Contains(Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!.Fields, field => field.Name == "LINKED_TWO");
    });

    [Fact]
    public Task Renaming_the_project_moves_both() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-twins-rename-", Seed);
        var project = shell.OpenProject();
        project.BeginRenameCommand.Press();
        project.RenameTo = "payments";

        await project.ConfirmRenameCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal("payments", Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject?.Name);
        AssertSaved(shell, vault =>
        {
            Assert.Equal(["payments"], ProjectCatalog.Read(vault).Names);
            Assert.Equal(["HOME_KEY", "LINKED_ONE", "LINKED_TWO", "TWIN_KEY"], Keys(vault, "payments", "prod"));
            Assert.Equal(3, vault.ReadEntries().Count(entry => entry.GroupPath == "env/payments"));
        });
    });

    [Fact]
    public Task Renaming_their_stage_keeps_both_in_it() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-twins-stage-", Seed);
        var project = shell.OpenProject();
        project.BeginRenameStage("prod");
        project.StageRenameTo = "production";

        await project.ConfirmRenameStageCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal(["dev", "production"], project.Columns.Select(column => column.Name));
        AssertSaved(shell, vault => Assert.Equal(["HOME_KEY", "LINKED_ONE", "LINKED_TWO", "TWIN_KEY"], Keys(vault, "billing", "production")));
    });

    [Fact]
    public Task Removing_their_stage_trashes_both_own_items_and_unlinks_the_others() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-twins-remove-", Seed);
        var project = shell.OpenProject();
        project.Columns.Single(column => column.Name == "prod").Remove!.Execute(null);
        Assert.Equal(["HOME_KEY", "TWIN_KEY", "2 linked values"], project.Removal!.Rows.Take(3).Select(row => row.Name));

        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        AssertGone(shell, ["dev"]);
    });

    [Fact]
    public Task Deleting_their_project_trashes_both_own_items_and_unlinks_the_others() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-twins-delete-", Seed);
        shell.OpenProject().BeginDeleteCommand.Press();

        await Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        AssertGone(shell, []);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Taking_one_out_leaves_the_other_and_it_can_be_undone_and_added_again(bool fromItems) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-twins-take-out-", Seed);
        var project = shell.OpenProject();
        project.SelectedProfile = "prod";
        shell.Settle();
        var two = Holding(shell.Session, "LINKED_TWO");
        var takeOut = fromItems
            ? project.Environments.Single(stage => stage.Name == "prod").Members.Single(row => row.KeysText == "LINKED_TWO").Remove
            : project.Rows.Single(row => row.Key == "LINKED_TWO").TakeOut!;

        await takeOut.ExecuteAsync(null);
        shell.Settle();

        AssertSaved(shell, vault => Assert.Equal(["HOME_KEY", "LINKED_ONE", "TWIN_KEY"], Keys(vault, "billing", "prod")));
        shell.Shell.Toasts.Shown.Single(shown => shown.Message.StartsWith("Took Stripe", StringComparison.Ordinal)).ActCommand.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();
        AssertSaved(shell, vault => Assert.Equal(["HOME_KEY", "LINKED_ONE", "LINKED_TWO", "TWIN_KEY"], Keys(vault, "billing", "prod")));

        project = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;
        project.SelectedProfile = "prod";
        await project.Rows.Single(row => row.Key == "LINKED_TWO").TakeOut!.ExecuteAsync(null);
        shell.Settle();
        project.BeginAddEntryToStageCommand.Press();
        var offered = Assert.Single(project.EntryCandidates, candidate => candidate.Entry == _stripe);
        Assert.Equal(two.Uuid, offered.Entry.Uuid);
        await project.AddItemCommand.ExecuteAsync(offered);
        shell.Settle();

        AssertSaved(shell, vault => Assert.Equal(["HOME_KEY", "LINKED_ONE", "LINKED_TWO", "TWIN_KEY"], Keys(vault, "billing", "prod")));
    });

    /// <summary>Two of one name with different values are each a choice, and only the one picked is marked.</summary>
    [Fact]
    public Task Picking_one_of_two_marks_that_one() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-twins-pick-", vault =>
        {
            Seed(vault);
            ProjectVariables.AddTwin(vault, "billing", "dev", "PORT", "81");
        });
        var project = shell.OpenProject();

        project.Rows.Single(row => row.Key == "PORT").Selected.Holders[1].Pick.Execute(null);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();

        Assert.Single(project.Rows.Single(row => row.Key == "PORT").Selected.Holders, holder => holder.IsChosen);
        AssertSaved(shell, vault => Assert.Equal("81", EnvResolution.Resolve(vault, "billing", "dev", TimeProvider.System).Variables.Single(variable => variable.Key == "PORT").Value));
    });

    [Fact]
    public Task Two_in_no_stage_are_both_offered() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-twins-offered-", Seed);
        var project = shell.OpenProject();
        project.BeginAddEntryToStageCommand.Press();

        var offered = project.EntryCandidates.Where(candidate => candidate.Entry == _stripe).ToList();
        Assert.Equal(2, offered.Select(candidate => candidate.Entry.Uuid).Distinct().Count());
        await project.AddItemCommand.ExecuteAsync(offered.Single(candidate => candidate.Entry.Uuid == Holding(shell.Session, "LINKED_TWO").Uuid));
        shell.Settle();

        AssertSaved(shell, vault => Assert.Equal(["LINKED_TWO", "PORT", "STRIPE_KEY"], Keys(vault, "billing", "dev")));
    });

    private static void AssertGone(RenderedShell shell, IReadOnlyList<string> stages) => AssertSaved(shell, vault =>
    {
        Assert.Equal(stages, ProjectCatalog.Read(vault).Find("billing")?.Environments.Select(stage => stage.Name) ?? []);
        Assert.Equal(stages.Count == 0 ? 3 : 2, vault.ReadRecycled().Count);
        var stripes = vault.ReadEntries().Where(entry => EntryName.Of(entry) == _stripe).Select(entry => _stripe with { Uuid = entry.Uuid }).ToList();
        Assert.Equal(2, stripes.Count);
        Assert.All(stripes, item => Assert.Empty(vault.Tags(item)!));
    });

    private static void AssertSaved(RenderedShell shell, Action<Vault> check)
    {
        using var reopened = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        check(reopened);
    }

    private static IReadOnlyList<string> Keys(Vault vault, string project, string stage) =>
        [.. EnvResolution.List(vault, project, stage).Variables.Select(variable => variable.Key).Order(StringComparer.Ordinal)];

    private static EntryName Holding(AppVaultSession session, string field) =>
        session.Read(vault => vault.ReadTags().Select(tagged => tagged.Name).Single(name => vault.Fields(name)!.Any(held => held.Name == field)), _stripe);

    private static void Seed(Vault vault)
    {
        ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");
        ProjectVariables.Set(vault, "billing", "prod", "HOME_KEY", "home-value");
        ProjectVariables.AddTwin(vault, "billing", "prod", "TWIN_KEY", "twin-value");

        foreach (var key in (string[])["LINKED_ONE", "LINKED_TWO"])
        {
            var held = vault.ReadEntries().Select(entry => entry.Uuid).ToHashSet(StringComparer.Ordinal);
            vault.AddEntry(new VaultEntry { GroupPath = _stripe.GroupPath, Title = _stripe.Title });
            var made = _stripe with { Uuid = vault.ReadEntries().Single(entry => !held.Contains(entry.Uuid)).Uuid };
            Assert.True(vault.SetFields(made, [new FieldWrite(key, "sk")]));
            Assert.True(vault.AddTag(made, "env:billing:prod"));
        }

        Assert.True(ProjectRecords.Ensure(vault, "billing").Changed);
    }
}
