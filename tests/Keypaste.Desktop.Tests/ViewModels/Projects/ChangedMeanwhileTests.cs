using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>What a person confirms acts only on what it showed them, and what a page holds follows a project that another computer or window changed.</summary>
[Trait("Level", "Integration")]
public sealed class ChangedMeanwhileTests : IDisposable
{
    private readonly TableFixture _on = new();

    private ProjectTableViewModel Table => _on.Table;

    private EnvProjectViewModel Project => _on.Project;

    public void Dispose() => _on.Dispose();

    /// <summary>A new environment's item goes for good, so Undo leaves it once anything was put in it, a file no program reads included.</summary>
    [Theory]
    [InlineData("a file")]
    [InlineData("another item")]
    public async Task Undo_of_a_new_environment_leaves_one_that_holds_anything_since(string since)
    {
        Assert.Null(await Table.CreateAsync("qa"));
        EntryName holder = null!;
        Elsewhere(vault =>
        {
            holder = Assert.Single(StageRemoval.Preview(vault, Table.Project, "qa").ToTrash);
            Assert.True(since == "a file"
                ? vault.AddAttachment(holder, "notes.pdf", new MemoryStream([1, 2]), out _)
                : vault.AddTag(ProjectTableSample.Stripe, "env:shopfront:qa"));
        });

        _on.Said[^1].Action!.Run();
        await Eventually.HoldsAsync(() => _on.Warned.Count > 0, TimeSpan.FromSeconds(10), "Undo said nothing");

        Assert.Contains("qa", Table.Environments);
        Assert.Equal(since == "a file" ? 1 : 0, _on.Session.Read(vault => vault.Attachments(holder)?.Count ?? -1, -1));
    }

    /// <summary>A value that arrives where the sheet said there was none is not replaced: the sheet says so and shows what is there now.</summary>
    [Theory]
    [InlineData("the destination")]
    [InlineData("the source")]
    public void Copying_values_changed_since_the_sheet_showed_them_copies_nothing(string changed)
    {
        Table.Open("staging");
        Project.BeginCopyValuesCommand.Execute(null);
        var copying = Project.CopyingValues!;
        Assert.Contains(copying.Rows, row => row is { Key: "STRIPE_WEBHOOK_SECRET", IsTicked: true });
        Elsewhere(vault => ProjectTableSample.Apply(vault, Table.Project, [.. ProjectTableSample.Key([changed == "the source" ? "dev" : "staging"], "STRIPE_WEBHOOK_SECRET", "made-up-elsewhere")]));

        copying.ConfirmCommand.Execute(null);

        Assert.False(Table.HasChanges);
        Assert.True(Project.IsCopyingValues);
        Assert.NotNull(copying.Problem);
        Assert.Equal(changed == "the source", copying.Rows.Single(row => row.Key == "STRIPE_WEBHOOK_SECRET").IsTicked);
        copying.Rows.Single(row => row.Key == "STRIPE_WEBHOOK_SECRET").IsTicked = true;
        copying.ConfirmCommand.Execute(null);
        Assert.Equal(1, Table.ChangeCount);
    }

    [Theory]
    [InlineData("staging")]
    [InlineData("dev")]
    public void An_environment_that_is_gone_ends_its_copy_with_nothing_copied(string gone)
    {
        Table.Open("staging");
        Project.BeginCopyValuesCommand.Execute(null);
        var copying = Project.CopyingValues!;
        Elsewhere(vault => ProjectTableSample.Apply(vault, Table.Project, gone == "dev"
            ? [.. Table.Keys.Select(key => new ProjectTableChange(ProjectTableChangeKind.RemoveValue, key.Name, "dev"))]
            : []));

        if (gone == "staging")
        {
            Elsewhere(vault => Assert.True(StageRemoval.Preview(vault, Table.Project, "staging").TryApply(vault, out _)));
        }

        copying.ConfirmCommand.Execute(null);

        Assert.False(Table.HasChanges);
        Assert.DoesNotContain(copying.Rows, row => row.IsTicked);
    }

    [Fact]
    public Task A_copy_confirmed_during_a_save_waits_with_its_sheet_open() => HeadlessSession.On(async () =>
    {
        Table.Open("staging");
        Project.BeginCopyValuesCommand.Execute(null);
        var copying = Project.CopyingValues!;
        Table.Type("SESSION_SECRET", "dev", "made-up-new");
        var saving = Table.SaveAllAsync();
        Assert.True(Table.IsSaving);
        copying.ConfirmCommand.Execute(null);
        Assert.True(Project.IsCopyingValues);
        Assert.False(copying.CancelCommand.CanExecute(null));

        await saving;
        await Eventually.HoldsAsync(() => !Project.IsCopyingValues, TimeSpan.FromSeconds(10), "the copy never came");
        Assert.True(_on.Cell("STRIPE_WEBHOOK_SECRET", "staging").IsChanged);
    });

    [Fact]
    public async Task A_rename_changes_only_the_items_there_were_when_the_name_was_checked()
    {
        Project.BeginRenameEnvironment("staging");
        var naming = Project.Naming!;
        naming.Name = "preview";
        Elsewhere(vault => Assert.True(vault.AddTag(ProjectTableSample.Stripe, "env:shopfront:staging")));

        await naming.ConfirmCommand.ExecuteAsync(null);
        Assert.NotNull(naming.Problem);
        Assert.Contains("staging", Table.Environments);

        await naming.ConfirmCommand.ExecuteAsync(null);
        Assert.Contains("preview", Table.Environments);
    }

    /// <summary>An item can gain a value without the list of items changing, so what a delete names is compared too.</summary>
    [Fact]
    public async Task A_delete_takes_no_value_that_came_after_it_was_shown()
    {
        Elsewhere(vault => vault.CreateVariableItem(new EntryName("env/shopfront", "ONE"), "env:shopfront:qa", new FieldWrite("ONE", "made-up")));
        Project.BeginRemoveEnvironment("qa");
        Elsewhere(vault => vault.SetFields(new EntryName("env/shopfront", "ONE"), [new FieldWrite("TWO", "made-up")]));

        await Project.ConfirmRemovalCommand.ExecuteAsync(null);

        Assert.NotNull(Project.RemovalProblem);
        Assert.Contains("qa", Table.Environments);
    }

    /// <summary>A file goes with its item, a program's or not, so the question names it.</summary>
    [Theory]
    [InlineData("SSH_KEY")]
    [InlineData("notes.pdf")]
    public async Task Deleting_an_environment_names_a_file_that_goes(string file)
    {
        Assert.Null(await Table.CreateAsync("qa"));
        Elsewhere(vault => Assert.True(vault.AddAttachment(StageRemoval.Preview(vault, Table.Project, "qa").ToTrash[0], file, new MemoryStream([1]), out _)));

        Project.BeginRemoveEnvironment("qa");

        Assert.Null(Project.Removal!.Statement);
        Assert.Contains(Project.Removal.Rows, row => row.Detail?.Contains(file, StringComparison.Ordinal) == true);
    }

    /// <summary>A copy is of the kind its source is saved as, and two of one text and another kind aren't the same.</summary>
    [Fact]
    public async Task A_copy_of_an_unsaved_value_is_saved_as_the_kind_its_source_is()
    {
        Table.Type("REVIEWS_ENABLED", "staging", "west");
        Table.CopyFrom(_on.Cell("REVIEWS_ENABLED", "prod"), _on.Cell("REVIEWS_ENABLED", "staging"));
        Assert.Null(await Table.CreateAsync("qa"));
        Table.Type("NODE_ENV", "qa", "west");
        Assert.Null(await Table.CreateAsync("uat"));
        Table.CopyFrom(_on.Cell("NODE_ENV", "uat"), _on.Cell("NODE_ENV", "qa"));
        Assert.False(_on.Cell("NODE_ENV", "uat").IsHidden);

        Assert.True(await Table.SaveAllAsync());

        Assert.Equal(_on.Cell("NODE_ENV", "qa").Saved.Type, _on.Cell("NODE_ENV", "uat").Saved.Type);
        Assert.Equal(_on.Cell("NODE_ENV", "qa").IsHidden, _on.Cell("NODE_ENV", "uat").IsHidden);
        Assert.Equal(_on.Cell("REVIEWS_ENABLED", "staging").Saved.Type, _on.Cell("REVIEWS_ENABLED", "prod").Saved.Type);
    }

    [Fact]
    public async Task The_same_text_of_another_kind_is_not_the_same_value()
    {
        Elsewhere(vault => ProjectTableEdit.Apply(vault, Table.Project,
        [
            new ProjectTableChange(ProjectTableChangeKind.SetValue, "NODE_ENV", "dev", "true") { Type = FieldType.Checkbox },
            new ProjectTableChange(ProjectTableChangeKind.SetValue, "NODE_ENV", "staging", "true") { Type = FieldType.Text },
        ]));
        Assert.NotEqual(_on.Cell("NODE_ENV", "dev").Saved.Type, _on.Cell("NODE_ENV", "staging").Saved.Type);
        Table.Open("staging");
        Project.BeginCopyValuesCommand.Execute(null);

        Assert.Contains(Project.CopyingValues!.Rows, row => row.Key == "NODE_ENV");
        Table.CopyFrom(_on.Cell("NODE_ENV", "staging"), _on.Cell("NODE_ENV", "dev"));
        Assert.True(await Table.SaveAllAsync());
        Assert.Equal(FieldType.Checkbox, _on.Cell("NODE_ENV", "staging").Saved.Type);
    }

    [Fact]
    public void Copying_says_which_logins_reach_both_of_the_ticked_keys_alone()
    {
        Table.Open("staging");
        Project.BeginCopyValuesCommand.Execute(null);
        var copying = Project.CopyingValues!;
        Assert.DoesNotContain("Stripe", copying.After, StringComparison.Ordinal);

        copying.Rows.Single(row => row.Key == "STRIPE_SECRET_KEY").IsTicked = true;
        Assert.Contains("Stripe", copying.After, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_key_whose_environment_goes_is_named_first_and_can_go_elsewhere()
    {
        Table.Open("staging");
        Table.AddKey("NEW_KEY");
        Table.NewKey!.Value.Load("made-up");
        Project.BeginRemoveEnvironment("staging");
        Assert.Contains(Project.Removal!.Rows, row => row.Detail?.Contains("NEW_KEY", StringComparison.Ordinal) == true);

        await Project.ConfirmRemovalCommand.ExecuteAsync(null);

        Assert.False(Table.FinishNewKey());
        Assert.NotNull(Table.NewKey!.Problem);
        Table.NewKey.Tick("dev", true);
        Assert.Null(Table.NewKey.Problem);
        Assert.True(Table.FinishNewKey());
    }

    [Fact]
    public async Task What_a_blank_project_showed_is_kept_once_it_is_saved()
    {
        using var on = new TableFixture("blank");
        on.Table.Open("prod");
        on.Table.AddKey("ONE");
        on.Table.NewKey!.Value.Load("made-up");
        Assert.True(await on.Table.SaveAllAsync());

        using var again = new EnvProjectViewModel(on.Session, on.Project.Clipboard, "blank", _ => { });
        Assert.Equal("prod", again.Table.InView);
    }

    [Fact]
    public void An_environment_made_again_under_a_name_is_another_one()
    {
        Table.Open("staging");
        Elsewhere(vault => Assert.True(StageRemoval.Preview(vault, Table.Project, "staging").TryApply(vault, out _)));
        Elsewhere(vault => ProjectTableSample.Apply(vault, Table.Project, [.. ProjectTableSample.Key(["staging"], "NODE_ENV", "other")]));

        using var again = new EnvProjectViewModel(_on.Session, Project.Clipboard, Table.Project, _ => { });
        Assert.True(again.Table.IsAll);
        again.Table.Open("staging");
        using var later = new EnvProjectViewModel(_on.Session, Project.Clipboard, Table.Project, _ => { });
        Assert.Equal("staging", later.Table.InView);
    }

    [Fact]
    public void A_dotenv_removed_on_disk_is_said_to_hold_nothing()
    {
        _on.Files.Set(Table.Project, new ProjectFolder(Path.Combine(_on.Home, "shop"), "staging") { KeepsFile = true, Stop = EnvFileStop.FileDeleted });

        Assert.Null(Project.Environments.Single(tab => tab.Name == "staging").KeptIn);
        Project.BeginRemoveEnvironment("staging");
        Assert.DoesNotContain(Project.Removal!.Rows, row => row.IsPath);
    }

    [Fact]
    public void A_filter_ends_with_what_it_filters_by()
    {
        using var on = new TableFixture("pair", vault =>
        {
            ProjectTableSample.Apply(vault, "pair", [.. ProjectTableSample.Key(["dev", "qa"], "ONE", "a", "b"), new ProjectTableChange(ProjectTableChangeKind.KeepName, "TWO")]);
        });
        on.Table.Open("qa");
        on.Table.Choose(TableFilter.Missing);
        Assert.Single(on.Table.Rows);
        Assert.Equal(WriteOutcome.Saved, on.Session.Write(vault => StageRemoval.Preview(vault, "pair", "qa").TryApply(vault, out _), _ => true).Outcome);
        on.Project.Reload();

        Assert.Equal((TableFilter.None, 2), (on.Table.Filter, on.Table.Rows.Count));
    }

    [Fact]
    public void Nothing_is_offered_that_cant_be_done()
    {
        using var blank = new TableFixture("blank");
        Assert.DoesNotContain(blank.Project.EnvironmentMenu("prod"), choice => choice.Icon is "pencil" or "trash");

        using var named = new TableFixture("named", vault => ProjectTableSample.Apply(vault, "named",
        [
            new ProjectTableChange(ProjectTableChangeKind.AddEnvironment, string.Empty, "dev"),
            new ProjectTableChange(ProjectTableChangeKind.AddEnvironment, string.Empty, "qa"),
            new ProjectTableChange(ProjectTableChangeKind.KeepName, "ONE"),
        ]));
        named.Table.Open("qa");
        Assert.Null(named.Table.NoValuesYet);
    }

    [Fact]
    public async Task A_failed_save_is_no_longer_said_once_its_changes_are_gone()
    {
        Table.Type("SESSION_SECRET", "dev", "made-up-new");
        File.WriteAllText(_on.Session.VaultPath!, "not a vault");
        Assert.False(await Table.SaveAllAsync());
        Assert.True(Table.HasSaveProblem);
        Table.ShowsChanges = true;
        Assert.Single(Table.Changes).Undo.Execute(null);

        Table.Type("SESSION_SECRET", "prod", "made-up-other");
        Assert.False(Table.HasSaveProblem);
    }

    /// <summary>An environment made elsewhere since is no part of the save, so Undo neither waits for it nor takes it out.</summary>
    [Fact]
    public async Task Undo_of_a_value_leaves_an_environment_made_since()
    {
        Assert.True(await Project.SaveAsync("dev", "SESSION_SECRET", "made-up-new"));
        Elsewhere(vault => ProjectTableSample.Apply(vault, Table.Project, [.. ProjectTableSample.Key(["qa"], "ONE", "made-up")]));

        await _on.UndoAsync(() => _on.Saved("SESSION_SECRET", "dev") != "made-up-new");

        Assert.Contains("qa", Table.Environments);
        Assert.Equal("made-up", _on.Saved("ONE", "qa"));
    }

    /// <summary>An environment whose last item left without a deletion keeps its ID, which what agents were told names, so Undo doesn't end it.</summary>
    [Fact]
    public async Task Undo_of_a_new_environment_leaves_an_id_that_was_there_before()
    {
        string? before = null;
        Elsewhere(vault => ProjectTableSample.Apply(vault, Table.Project, [.. ProjectTableSample.Key(["qa"], "ONE", "made-up")]));
        Elsewhere(vault =>
        {
            before = TestRules.Environment(vault, Table.Project, "qa").Stage;
            vault.RemoveTags(new EntryName("env/shopfront", "ONE"), ["env:shopfront:qa"]);
        });
        Assert.DoesNotContain("qa", Table.Environments);
        Assert.Null(await Table.CreateAsync("qa"));

        await _on.UndoAsync(() => !Table.Environments.Contains("qa"));

        Elsewhere(vault => Assert.Equal(before, TestRules.Environment(vault, Table.Project, "qa").Stage));
    }

    /// <summary>One write, so a failure leaves nothing half made, and Undo takes out what was asked for alone.</summary>
    [Fact]
    public async Task Creating_an_environment_in_a_blank_project_is_one_write()
    {
        using var on = new TableFixture("blank");
        var writes = 0;
        on.Session.Saved += (_, _) => writes++;

        Assert.Null(await on.Table.CreateAsync("qa"));

        Assert.Equal(1, writes);
        Assert.Equal(["dev", "qa", "prod"], on.Table.Environments);
        await on.UndoAsync(() => !on.Table.Environments.Contains("qa"));
        Assert.Equal(["dev", "prod"], on.Table.Environments);
        Assert.False(on.Session.Read(vault => ProjectTable.Read(vault, "blank", new ValueMarks(), TimeProvider.System).Environments.Count == 0, true));
    }

    /// <summary>A value gone from the vault before the page read it again: none of the copies is made.</summary>
    [Fact]
    public async Task Copies_are_made_all_or_none()
    {
        Assert.Null(await Table.CreateAsync("qa"));
        List<TableCopy> copies = [.. new[] { "NODE_ENV", "SESSION_SECRET" }.Select(key => TableCopy.Of(_on.Cell(key, "qa"), _on.Cell(key, "dev")))];
        Assert.Equal(WriteOutcome.Saved, _on.Session.Write(vault => { ProjectTableEdit.Apply(vault, Table.Project, [new ProjectTableChange(ProjectTableChangeKind.RemoveValue, "SESSION_SECRET", "dev")]); return true; }, _ => true).Outcome);

        Assert.False(await Table.CopyAsync(copies));

        Assert.False(Table.HasChanges);
    }

    /// <summary>What another computer put where a change waits is not written over until the person has seen it; the other changes are saved.</summary>
    [Theory]
    [InlineData("copied")]
    [InlineData("typed")]
    [InlineData("removed")]
    public async Task A_change_made_over_what_is_no_longer_there_waits_to_be_looked_at(string made)
    {
        var key = made == "removed" ? "SESSION_SECRET" : "STRIPE_WEBHOOK_SECRET";

        if (made == "copied")
        {
            Table.CopyFrom(_on.Cell(key, "staging"), _on.Cell(key, "dev"));
        }
        else if (made == "typed")
        {
            Table.Type(key, "staging", "made-up-typed");
        }
        else
        {
            Table.Clear(_on.Cell(key, "staging"));
        }

        Table.Type("SESSION_SECRET", "prod", "made-up-other");
        Elsewhere(vault => ProjectTableSample.Apply(vault, Table.Project, [.. ProjectTableSample.Key(["staging"], key, "made-up-elsewhere")]));

        Assert.False(await Table.SaveAllAsync());

        Assert.Equal(("made-up-elsewhere", "made-up-other"), (_on.Saved(key, "staging"), _on.Saved("SESSION_SECRET", "prod")));
        Assert.Contains(key, Table.SaveProblem, StringComparison.Ordinal);
        Assert.Contains("staging", Table.SaveProblem, StringComparison.Ordinal);
        Assert.Equal(1, Table.ChangeCount);

        Assert.True(await Table.SaveAllAsync());
        Assert.NotEqual("made-up-elsewhere", _on.Saved(key, "staging"));
    }

    /// <summary>One login's value typed is one change, so it waits whole where any place it was typed over changed.</summary>
    [Fact]
    public async Task A_login_changed_since_its_value_was_typed_is_not_written_over()
    {
        var used = _on.Cell("STRIPE_SECRET_KEY", "dev");
        var login = used.Login!;
        Table.Type(used.Row.Name, used.Environment, "made-up-typed");
        Elsewhere(vault => vault.EditItem(login.Item, new ItemEdit { Fields = [new FieldEdit(login.Field, login.Field, "made-up-elsewhere")] }));

        Assert.False(await Table.SaveAllAsync());

        Assert.Equal("made-up-elsewhere", _on.Saved(used.Row.Name, used.Environment));
        Assert.True(Table.HasChanges);
    }

    /// <summary>A key typed for an environment that was deleted and made again elsewhere is not saved in the other one unasked.</summary>
    [Fact]
    public async Task A_new_key_waits_where_its_environment_is_another_one_now()
    {
        Elsewhere(vault => ProjectTableSample.Apply(vault, Table.Project, [.. ProjectTableSample.Key(["qa"], "ONE", "made-up")]));
        Table.Type("NEW_KEY", "qa", "made-up-new");
        Elsewhere(vault =>
        {
            Assert.True(StageRemoval.Preview(vault, Table.Project, "qa").TryApply(vault, out _));
            ProjectTableSample.Apply(vault, Table.Project, [.. ProjectTableSample.Key(["qa"], "TWO", "made-up")]);
        });

        Assert.False(await Table.SaveAllAsync());
        Assert.Null(_on.Saved("NEW_KEY", "qa"));

        Assert.True(await Table.SaveAllAsync());
        Assert.Equal("made-up-new", _on.Saved("NEW_KEY", "qa"));
    }

    /// <summary>Renaming the environment and marking the key are the person's own, and change nothing a waiting value was typed over.</summary>
    [Fact]
    public async Task What_the_person_does_beside_a_waiting_change_does_not_hold_it_back()
    {
        Table.Type("SESSION_SECRET", "staging", "made-up-typed");
        Assert.Null(await Project.RenameEnvironmentAsync("staging", "preview"));
        Assert.Null(await Table.CreateAsync("qa"));
        await Table.SetNotSecretAsync(Table.Find("SESSION_SECRET")!, true);

        Assert.True(await Table.SaveAllAsync());
        Assert.Equal("made-up-typed", _on.Saved("SESSION_SECRET", "preview"));
    }

    /// <summary>An environment of the same name is another one, and a key can gain a third holder with nothing else the cell shows changing.</summary>
    [Theory]
    [InlineData("another environment")]
    [InlineData("another holder")]
    public void A_copy_is_not_made_into_what_only_looks_the_same(string change)
    {
        Elsewhere(vault =>
        {
            vault.CreateVariableItem(new EntryName("env/shopfront", "first"), "env:shopfront:qa", new FieldWrite("NODE_ENV", "one"));
            vault.CreateVariableItem(new EntryName("env/shopfront", "second"), "env:shopfront:qa", new FieldWrite("NODE_ENV", "two"));
        });
        var key = change == "another environment" ? "SESSION_SECRET" : "NODE_ENV";
        var copy = TableCopy.Of(_on.Cell(key, "qa"), _on.Cell(key, "dev"));

        if (change == "another environment")
        {
            Elsewhere(vault => Assert.True(StageRemoval.Preview(vault, Table.Project, "qa").TryApply(vault, out _)));
            Elsewhere(vault => ProjectTableSample.Apply(vault, Table.Project, [.. ProjectTableSample.Key(["qa"], "ONE", "made-up")]));
        }
        else
        {
            Elsewhere(vault => vault.CreateVariableItem(new EntryName("env/shopfront", "third"), "env:shopfront:qa", new FieldWrite("NODE_ENV", "three")));
        }

        Table.CopyFrom(_on.Cell(key, "qa"), _on.Cell(key, "dev"));
        Table.DropChanges();
        Assert.True(Table.CopyOneAsync(copy).IsCompletedSuccessfully);

        Assert.False(Table.HasChanges);
    }

    /// <summary>An item in two environments is split by a value typed in one, which makes the typed value a new one, and its copy with it.</summary>
    [Fact]
    public async Task A_copy_of_a_value_typed_over_a_shared_item_is_the_kind_its_source_becomes()
    {
        Elsewhere(vault =>
        {
            var name = new EntryName("env/shopfront", "SHARED");
            vault.CreateVariableItem(name, "env:shopfront:dev", new FieldWrite("SHARED", "made-up"));
            vault.EditItem(name, new ItemEdit { Fields = [new FieldEdit("SHARED", "SHARED", "made-up", true, FieldType.Certificate)] });
            Assert.True(vault.AddTag(name, "env:shopfront:staging"));
        });
        Assert.Equal(FieldType.Certificate, _on.Cell("SHARED", "staging").Saved.Type);
        Table.Type("SHARED", "staging", "made-up-typed");
        Table.CopyFrom(_on.Cell("SHARED", "prod"), _on.Cell("SHARED", "staging"));

        Assert.True(await Table.SaveAllAsync());

        Assert.Equal(_on.Cell("SHARED", "staging").Saved.Type, _on.Cell("SHARED", "prod").Saved.Type);
        Assert.Equal(FieldType.Certificate, _on.Cell("SHARED", "dev").Saved.Type);
    }

    /// <summary>A file still holding one environment's values while a switch to another waits for an answer is named by what it holds.</summary>
    [Fact]
    public void A_delete_names_the_dotenv_that_holds_the_values_now()
    {
        var folder = Path.Combine(_on.Home, "shop");
        _on.Files.Set(Table.Project, new ProjectFolder(folder, "prod") { KeepsFile = true, Stop = EnvFileStop.LeavesOut, File = new KeptEnvState(folder, ".env", Table.Project, "prod", KeptEnvStatus.LeavesOut) { FileStage = "staging" } });

        Project.BeginRemoveEnvironment("staging");
        Assert.Contains(Project.Removal!.Rows, row => row.IsPath);
        Project.BeginRemoveEnvironment("prod");
        Assert.DoesNotContain(Project.Removal!.Rows, row => row.IsPath);
    }

    /// <summary>Access goes with an environment only where the rule that gives it is about that environment alone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_delete_says_whether_the_rule_that_gives_agents_access_ends_with_it(bool isItsOwn)
    {
        using var on = new TableFixture(seed: vault =>
        {
            var place = TestRules.Environment(vault, "shopfront", "staging");
            TestRules.Keep(vault, rules => rules.SayingIn(vault, AccessActions.Use, AccessRule.Allow, isItsOwn ? place : place with { Stage = null }, "Cursor"));
        });

        on.Project.BeginRemoveEnvironment("staging");

        var said = on.Project.Removal!.Rows.Single(row => row.Name == "Cursor").Detail!;
        Assert.StartsWith("Uses staging without asking", said, StringComparison.Ordinal);
        Assert.Equal(isItsOwn, said.EndsWith("That ends.", StringComparison.Ordinal));
    }

    // Written to the same vault by another computer or window, which the page then reads.
    private void Elsewhere(Action<Vault> change)
    {
        Assert.Equal(WriteOutcome.Saved, _on.Session.Write(
            vault =>
            {
                change(vault);
                return true;
            },
            changed => changed).Outcome);
        Project.Reload();
    }
}
