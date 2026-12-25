using CommunityToolkit.Mvvm.Input;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>What a project says and changes when a save ends late or the vault changed meanwhile: the row and a run agree, and a project left alone stays alone.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class LateSaveTests
{
    private static readonly EntryName _live = new("services", "Live");
    private static readonly EntryName _test = new("services", "Test");
    private static readonly EntryName _first = new("services", "First");
    private static readonly EntryName _second = new("services", "Second");
    private static readonly EntryName _third = new("services", "Third");
    private static readonly DateTimeOffset _past = new(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);

    /// <summary>A project deleted or renamed by a save that ends after the person opened another leaves that other one open.</summary>
    [Theory]
    [InlineData("delete")]
    [InlineData("rename")]
    [InlineData("rename, then Items")]
    [InlineData("delete, then typing")]
    [InlineData("rename, then typing")]
    public Task A_late_save_leaves_the_project_in_view_alone(string change) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-late-save-late-", vault =>
        {
            Seed(vault);
            ProjectVariables.Set(vault, "alpha", "dev", "PORT", "1");
            ProjectVariables.Set(vault, "omega", "dev", "PORT", "2");
        });
        var project = shell.OpenProject();
        shell.Settle();
        var first = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);

        if (change.StartsWith("delete", StringComparison.Ordinal))
        {
            project.BeginDeleteCommand.Press();
            Assert.NotNull(project.Removal);
        }
        else
        {
            project.BeginRenameCommand.Press();
            project.RenameTo = "renamed";
        }

        using var held = LockDuringASaveTests.Held.At(shell.Session.Unlocked!, "writing");
        var saving = shell.Session.WriteAsync(vault => vault.AddTag(_test, "first"), added => added);
        held.WaitUntilReached();
        var waiting = change.StartsWith("delete", StringComparison.Ordinal) ? project.ConfirmRemovalCommand.ExecuteAsync(null) : project.ConfirmRenameCommand.ExecuteAsync(null);

        if (change == "rename, then Items")
        {
            shell.Shell.Current = Destinations.Of(DestinationKind.Entries);
        }
        else
        {
            shell.Shell.OpenProjectCommand.Press("omega");
        }

        var asked = shell.Shell.HasDiscardPrompt;
        if (asked)
        {
            shell.Shell.ConfirmDiscardCommand.Press();
        }

        // A name still being saved is asked about, and the answer builds the screen again.
        Assert.Equal(change.StartsWith("rename", StringComparison.Ordinal), asked);
        var screen = shell.Shell.Content as EnvSetsViewModel ?? first;
        var typing = change.EndsWith("typing", StringComparison.Ordinal);
        if (typing)
        {
            screen.OpenProject!.Paste.NewName = "HALF_TYPED";
        }

        var (inView, left) = (screen.OpenProject, screen.OpenProject?.Name);
        held.Release();
        await saving;
        await waiting;
        shell.Settle();

        Assert.Equal(left, screen.OpenProject?.Name);
        Assert.Equal(change == "rename, then Items" ? null : "omega", left);

        if (left is null)
        {
            Assert.Empty(screen.Projects);
            return;
        }

        Assert.Same(inView, screen.OpenProject);
        Assert.Equal(typing ? "HALF_TYPED" : string.Empty, inView!.Paste.NewName);
        string[] listed = change.StartsWith("delete", StringComparison.Ordinal) ? ["alpha", "omega"] : ["alpha", "omega", "renamed"];
        Assert.Equal(listed, screen.Projects);
        Assert.Equal(listed, shell.Shell.SidebarRows.OfType<ProjectRow>().Select(row => row.Name).Order(StringComparer.Ordinal));
    });

    [Theory]
    [InlineData("both expired")]
    [InlineData("both broken apart")]
    [InlineData("one expired, one broken")]
    [InlineData("one in Trash")]
    [InlineData("alike, the first expired")]
    [InlineData("picked, then expired")]
    [InlineData("picked, then broken")]
    [InlineData("picked, then in Trash")]
    [InlineData("three, picked, then in Trash")]
    [InlineData("three, picked, then out of the stage")]
    public Task The_row_says_what_the_run_does(string mix) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-late-save-mix-", vault =>
        {
            Seed(vault);
            var live = FieldReferences.To(_live with { Uuid = vault.EntryUuid(_live) }, "KEY");
            Hold(vault, _first, mix is "both broken apart" or "picked, then broken" ? live : "first-value");
            Hold(vault, _second, mix is "both broken apart" or "one expired, one broken" ? "kp:///services/Gone?id=00000000000000000000000000000000#KEY" : mix is "alike, the first expired" ? "first-value" : "second-value");
            if (mix.StartsWith("three", StringComparison.Ordinal))
            {
                Hold(vault, _third, "third-value");
            }

            if (mix is "both expired" or "one expired, one broken" or "alike, the first expired")
            {
                vault.SetExpiryUnchecked(_first, _past);
            }

            if (mix is "both expired")
            {
                vault.SetExpiryUnchecked(_second, _past);
            }

            if (mix is "both broken apart")
            {
                Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_live));
            }

            if (mix is "one in Trash")
            {
                Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_first));
            }
        });
        var project = shell.OpenProject();
        shell.Settle();

        if (mix.Contains("picked", StringComparison.Ordinal))
        {
            Assert.True(Row(project).HasPicker);
            Compare("before the pick");
            await ((IAsyncRelayCommand)Row(project).Holders.Single(holder => holder.Title == "First").Pick).ExecuteAsync(null);
            shell.Settle();
            Assert.False(project.HasRefused);
            Compare("once picked");
            var write = await shell.Session.WriteAsync(
                vault =>
                {
                    if (mix.EndsWith("expired", StringComparison.Ordinal))
                    {
                        vault.SetExpiryUnchecked(_first, _past);
                    }
                    else if (mix.EndsWith("broken", StringComparison.Ordinal))
                    {
                        vault.RemoveEntry(_live);
                    }
                    else if (mix.EndsWith("stage", StringComparison.Ordinal))
                    {
                        vault.RemoveTags(_first, ["env:billing"]);
                    }
                    else
                    {
                        vault.RemoveEntry(_first);
                    }

                    return true;
                },
                changed => changed);
            Assert.Equal(WriteOutcome.Saved, write.Outcome);
            project.Reload();
            shell.Settle();
        }

        Compare("at the end");

        void Compare(string when)
        {
            var run = shell.Session.Read(vault => EnvResolution.Resolve(vault, "billing", "dev", shell.Clock), null)!;
            var asks = run.LacksOnlyPicks;
            var stops = run.Outcome == EnvOutcome.Unusable && !asks;
            Assert.True((stops, asks) == (project.HasRefused, Row(project).NeedsPick) && Row(project).IsRefused == stops && Row(project).HasPicker == (asks || Row(project).Selected.Picked),
                $"{when}: a run stops {stops}, asks {asks}; the line {project.HasRefused} ({project.RefusedLabel}), the row refused {Row(project).IsRefused}, needs a pick {Row(project).NeedsPick}, picker {Row(project).HasPicker}, tip {Row(project).Tip}");
        }
    });

    /// <summary>An error the project in view shows is not cleared by another's save ending.</summary>
    [Fact]
    public Task A_late_save_clears_no_error_of_the_project_in_view() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-late-save-error-", vault =>
        {
            Seed(vault);
            ProjectVariables.Set(vault, "omega", "dev", "PORT", "2");
        });
        var project = shell.OpenProject();
        shell.Settle();
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        project.BeginDeleteCommand.Press();
        using var held = LockDuringASaveTests.Held.At(shell.Session.Unlocked!, "writing");
        var saving = shell.Session.WriteAsync(vault => vault.AddTag(_test, "first"), added => added);
        held.WaitUntilReached();
        var waiting = project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Shell.OpenProjectCommand.Press("omega");
        screen.OpenProject!.SelectedProfile = "not a stage";
        var said = screen.Error;
        Assert.NotNull(said);
        held.Release();
        await saving;
        await waiting;
        shell.Settle();

        Assert.Equal(said, screen.Error);
    });

    /// <summary>A stage that reads the variable through its own link changes with it, so what is about to change it names that stage.</summary>
    [Fact]
    public Task Link_names_a_stage_that_reads_the_variable_through_a_link() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-late-save-chain-", vault =>
        {
            Seed(vault);
            Hold(vault, _first, FieldReferences.To(_live with { Uuid = vault.EntryUuid(_live) }, "KEY"));
            vault.AddEntry(new VaultEntry { GroupPath = _second.GroupPath, Title = _second.Title });
            Assert.True(vault.SetFields(_second, [new FieldWrite("SHOP_KEY", FieldReferences.To(_first with { Uuid = vault.EntryUuid(_first) }, "API_KEY"))]));
            Assert.True(vault.AddTag(_second, "env:shop:prod"));
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_live));
        });
        var project = shell.OpenProject();
        shell.Settle();
        Assert.Equal(EnvOutcome.Unusable, Shop().Outcome);
        var row = project.Variables.Single(variable => variable.Key == "API_KEY");
        project.BeginReplace(row);
        Assert.Contains(", which billing/dev and shop/prod read", project.ReplacePrompt, StringComparison.Ordinal);
        project.BeginRemove(row);
        Assert.EndsWith(", which billing/dev and shop/prod read?", project.RemovePrompt, StringComparison.Ordinal);
        project.CancelRemoveCommand.Press();
        Row(project).Broken!.Link.Execute(null);
        shell.Settle();
        var said = project.Link.Reaches;
        await project.Link.ChooseCommand.ExecuteAsync(project.Link.PickOptions.Single(pick => pick.Item.Title == "Test" && pick.Field == "KEY"));
        shell.Settle();
        var after = Shop();
        Assert.Equal("Links API_KEY on services/First, which billing/dev and shop/prod read.", said);
        Assert.True(after.Outcome != EnvOutcome.Resolved || said.Contains("shop/prod", StringComparison.Ordinal), $"shop/prod went from refused to {after.Outcome}, protected {after.RequiresLiveApproval}; the picker said '{said}'");

        EnvResolved Shop() => shell.Session.Read(vault => EnvResolution.Resolve(vault, "shop", "prod", shell.Clock), null)!;
    });

    /// <summary>What a pick of an item deleted meanwhile leaves behind.</summary>
    [Fact]
    public Task A_pick_deleted_meanwhile_is_said_and_can_be_put_right() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-late-save-trash-", vault =>
        {
            Seed(vault);
            Hold(vault, _first, FieldReferences.To(_live with { Uuid = vault.EntryUuid(_live) }, "KEY"));
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_live));
        });
        var project = shell.OpenProject();
        shell.Settle();
        Row(project).Broken!.Link.Execute(null);
        shell.Settle();
        var pick = project.Link.PickOptions.Single(found => found.Item.Title == "Test" && found.Field == "KEY");
        Assert.Equal(WriteOutcome.Saved, (await shell.Session.WriteAsync(vault => vault.RemoveEntry(_test) == DeletionOutcome.Recycled, gone => gone)).Outcome);
        await project.Link.ChooseCommand.ExecuteAsync(pick);
        shell.Settle();
        var row = Row(project);
        Assert.True(row.IsRefused && project.HasRefused);
        Assert.Equal("Missing: Test › KEY was deleted", row.Broken!.Words);
        await row.Broken.Restore!.ExecuteAsync(null);
        shell.Settle();
        Assert.Equal("test-value", shell.Session.Read(vault => EnvResolution.Resolve(vault, "billing", "dev", shell.Clock), null)!.VariableOf("API_KEY")?.Value);
    });

    private static EnvKeyRow Row(EnvProjectViewModel project) => project.Rows.Single(row => row.Key == "API_KEY");

    private static void Seed(Vault vault)
    {
        foreach (var (name, value) in ((EntryName, string)[])[(_live, "live-value"), (_test, "test-value")])
        {
            vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title });
            Assert.True(vault.SetFields(name, [new FieldWrite("KEY", value, Type: FieldType.Secret)]));
        }

        ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");
    }

    private static void Hold(Vault vault, EntryName item, string value)
    {
        vault.AddEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title });
        Assert.True(vault.SetFields(item, [new FieldWrite("API_KEY", value)]));
        Assert.True(vault.AddTag(item, "env:billing"));
    }
}
