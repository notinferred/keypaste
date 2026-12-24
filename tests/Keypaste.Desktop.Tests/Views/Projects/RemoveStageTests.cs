using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Remove stage… asks in a sheet that says what goes to Trash and what stays, and does all of it or nothing.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class RemoveStageTests
{
    private static readonly EntryName _stripe = new("services", "Stripe");

    [Fact]
    public Task The_sheet_names_what_goes_and_removing_trashes_only_the_stages_own_values() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-remove-stage-", Seed);
        var project = shell.OpenProject();
        project.SelectedProfile = "prod";
        shell.Settle();

        var (menu, _) = shell.OpenMenu("ProjectMore");
        var remove = menu.Items.OfType<MenuItem>().Single(item => item.Name == "ProjectRemoveStage");
        remove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        shell.Settle();

        Assert.True(shell.Named<Button>("CancelRemoval").IsFocused);
        Assert.Equal("Remove the prod stage?", project.Removal!.Question);
        Assert.Equal("Removes prod and moves the values typed in it to Trash.", project.Removal.Statement);
        Assert.Equal(
            [("A_KEY", "typed in prod · to Trash"), ("B_KEY", "typed in prod · to Trash"), ("C_KEY", "typed in prod · to Trash"), ("and 1 more", string.Empty), ("1 linked value", "its item stays"), ("Stripe", "agents may no longer have to ask")],
            project.Removal.Rows.Select(row => (row.Name, row.Amount)));

        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal("dev", project.SelectedProfile);
        Assert.Equal(["dev"], project.Columns.Select(column => column.Name));
        Assert.Equal(4, shell.Session.Read(vault => vault.ReadRecycled().Count, 0));
        Assert.Empty(shell.Session.Read(vault => vault.Tags(_stripe) ?? [], ["unread"]));
        Assert.Equal(["dev"], Stages(shell.Session));
    });

    /// <summary>The item that stays was untagged on purpose, so the project's record says nothing of it.</summary>
    [Fact]
    public Task Removing_a_stage_of_a_project_with_a_record_shows_no_unmatched_notice() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-remove-stage-record-", vault =>
        {
            Seed(vault);
            Assert.True(ProjectRecords.Ensure(vault, "billing").Changed);
        });
        var project = shell.OpenProject();
        project.Columns.Single(column => column.Name == "prod").Remove!.Execute(null);

        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal(["dev"], Stages(shell.Session));
        Assert.Null(project.RecordNotice);
    });

    /// <summary>An item another protected stage still holds, or a stage that protected nothing, says nothing about agents.</summary>
    [Fact]
    public Task Nothing_is_said_of_agents_while_the_item_stays_protected() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-remove-stage-protected-", vault =>
        {
            Seed(vault);
            Assert.True(vault.AddTag(_stripe, "env:shop:prod"));
            Assert.True(vault.AddTag(_stripe, "env:billing:qa"));
        });
        var project = shell.OpenProject();

        foreach (var stage in (string[])["prod", "qa"])
        {
            project.Columns.Single(column => column.Name == stage).Remove!.Execute(null);
            Assert.DoesNotContain(project.Removal!.Rows, row => row.Amount.Contains("agents", StringComparison.Ordinal));
            project.CancelRemovalCommand.Press();
        }
    });

    [Fact]
    public Task Escape_leaves_the_stage_and_dev_has_nothing_to_remove() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-remove-stage-escape-", Seed);
        var project = shell.OpenProject();

        Assert.False(project.BeginRemoveSelectedStageCommand.CanExecute(null));
        Assert.Null(project.Columns.Single(column => column.Name == "dev").Remove);

        project.Columns.Single(column => column.Name == "prod").Remove!.Execute(null);
        shell.Settle();
        shell.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        shell.Settle();

        Assert.False(project.IsConfirmingRemoval);
        Assert.Equal(["dev", "prod"], Stages(shell.Session));
    });

    [Fact]
    public Task A_failed_save_removes_nothing() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-remove-stage-fails-", Seed);
        var project = shell.OpenProject();
        project.Columns.Single(column => column.Name == "prod").Remove!.Execute(null);
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal(["dev", "prod"], Stages(shell.Session));
        Assert.Equal(5, shell.Session.Read(vault => EnvResolution.List(vault, "billing", "prod").Variables.Count, 0));
        Assert.Equal(0, shell.Session.Read(vault => vault.ReadRecycled().Count, -1));
        Assert.NotNull(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error);
    });

    [Fact]
    public Task A_variable_being_typed_in_the_stage_is_asked_about_first() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-remove-stage-draft-", Seed);
        var project = shell.OpenProject();
        project.SelectedProfile = "prod";
        project.Paste.NewName = "HALF_TYPED";
        shell.Settle();

        project.BeginRemoveSelectedStageCommand.Press();
        shell.Settle();

        Assert.False(project.IsConfirmingRemoval);
        Assert.Equal("HALF_TYPED", project.Paste.NewName);
    });

    [Fact]
    public Task Locking_the_vault_midway_removes_nothing_and_the_other_vaults_stage_is_untouched() => ImportWithTwoVaultsTests.WithAcmeInView((shell, acme, _) =>
    {
        foreach (var session in (AppVaultSession[])[shell.Session, acme.Session])
        {
            Assert.Equal(WriteOutcome.Saved, session.Write(vault => new EnvStore(vault).Set("billing", "prod", "A_KEY", "value").Refusal is null, changed => changed).Outcome);
        }

        var project = shell.OpenProject();
        project.Columns.Single(column => column.Name == "prod").Remove!.Execute(null);
        shell.Settle();

        var path = acme.Session.VaultPath!;
        shell.Shell.Vaults!.LockAlone(acme);
        shell.Shell.CountWhenAVaultChanged();
        shell.Settle();

        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Button>(), button => button.Name == "ConfirmRemoval" && button.IsEffectivelyVisible);
        Assert.Equal(["dev", "prod"], Stages(shell.Session));
        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal("value", EnvResolution.List(reopened, "billing", "prod").Variables.Single().Value);
        return Task.CompletedTask;
    });

    private static List<string> Stages(AppVaultSession session) =>
        session.Read(vault => ProjectCatalog.Read(vault).Find("billing")!.Environments.Select(stage => stage.Name).ToList(), []);

    private static void Seed(Vault vault)
    {
        var store = new EnvStore(vault);

        foreach (var key in (string[])["A_KEY", "B_KEY", "C_KEY", "D_KEY"])
        {
            Assert.Null(store.Set("billing", "prod", key, "value").Refusal);
        }

        vault.AddEntry(new VaultEntry { GroupPath = _stripe.GroupPath, Title = _stripe.Title, Password = "login" });
        Assert.True(vault.SetFields(_stripe, [new FieldWrite("STRIPE_KEY", "sk")]));
        Assert.True(vault.AddTag(_stripe, "env:billing:prod"));
    }
}
