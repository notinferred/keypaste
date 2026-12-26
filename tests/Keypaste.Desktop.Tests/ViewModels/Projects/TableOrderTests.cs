using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>What is typed, saved and taken back in a project's table, whatever else happens in between.</summary>
[Trait("Level", "UI")]
public sealed class TableOrderTests : IDisposable
{
    private const string _started = "made-up-star";
    private const string _whole = "made-up-started-and-finished";

    private readonly TableFixture _on = new();

    private ProjectTableViewModel Table => _on.Table;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _on.Dispose();

    /// <summary>One session can open another vault, which can hold a project and keys of the same names.</summary>
    [Fact]
    public async Task What_is_typed_is_saved_only_in_the_vault_it_was_typed_for()
    {
        using var other = new TempVault();

        using (var vault = ClaimedVault.Open(other.Path_, TempVault.Password))
        {
            ProjectTableSample.Fill(vault);
            vault.Save();
        }

        Table.Type("SESSION_SECRET", "prod", "made-up-for-the-first");
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _on.Session.TryUnlock(other.Path_, master.Value));

        var saved = await Table.SaveAllAsync();

        Assert.Equal("made-up-session-shared", _on.Session.Read(vault => ProjectTable.ReadValue(vault, ProjectTableSample.Shopfront, "SESSION_SECRET", "prod"), null));
        Assert.False(saved);
        Assert.True(_on.Project.IsLockedOut);
    }

    [Fact]
    public async Task Undo_restores_a_logins_value_changed_through_a_key_added_with_it()
    {
        Assert.Null(Table.Find("PAY_KEY"));
        Table.AddKey("PAY_KEY");
        Assert.True(Table.FinishNewKey());
        var picker = new LoginPickerViewModel(Table, _on.Cell("PAY_KEY", "prod"), () => { });
        Assert.Single(picker.Logins, login => login.Title == "Stripe").Fields.Single(field => field.Name == "Secret key").Use.Execute(null);
        Table.Type("PAY_KEY", "prod", "made-up-stripe-new");
        Assert.True(await Table.SaveAllAsync());
        Assert.Equal("made-up-stripe-new", _on.Saved("STRIPE_SECRET_KEY", "dev"));

        await _on.UndoAsync(() => Table.Find("PAY_KEY") is null);

        Assert.Equal("made-up-stripe-secret", _on.Saved("STRIPE_SECRET_KEY", "dev"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Undo_takes_back_a_value_in_an_environment_added_with_it(bool withAnother)
    {
        Assert.Null(Table.AddEnvironment("preview"));
        Table.Type("SESSION_SECRET", "preview", "made-up-preview");

        if (withAnother)
        {
            Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        }

        Assert.True(await Table.SaveAllAsync());
        Assert.Equal("made-up-preview", _on.Saved("SESSION_SECRET", "preview"));

        Assert.NotNull(_on.Said[^1].Action);
        await _on.UndoAsync(() => !Table.Environments.Contains("preview"));

        Assert.Null(_on.Saved("SESSION_SECRET", "preview"));
        Assert.Equal("made-up-session-shared", _on.Saved("SESSION_SECRET", "prod"));
    }

    [Fact]
    public async Task Undo_leaves_an_added_environment_that_holds_something_else_since()
    {
        Assert.Null(Table.AddEnvironment("preview"));
        Table.Type("SESSION_SECRET", "preview", "made-up-preview");
        Assert.True(await Table.SaveAllAsync());
        Elsewhere(new ProjectTableChange(ProjectTableChangeKind.SetValue, "NODE_ENV", "preview", "made-up-since"));

        await _on.UndoAsync(() => !_on.Cell("SESSION_SECRET", "preview").HasValue);

        Assert.Contains("preview", Table.Environments);
        Assert.Null(_on.Saved("SESSION_SECRET", "preview"));
        Assert.Equal("made-up-since", _on.Saved("NODE_ENV", "preview"));
    }

    [Fact]
    public async Task Undo_keeps_the_name_of_a_key_that_had_no_value_until_its_first_environment_was_added()
    {
        Table.AddKey("NAME_ONLY");
        Assert.True(Table.FinishNewKey());
        Assert.True(await Table.SaveAllAsync());
        Assert.Null(Table.AddEnvironment("preview"));
        Table.Type("NAME_ONLY", "preview", "made-up-preview");
        Assert.True(await Table.SaveAllAsync());

        await _on.UndoAsync(() => !Table.Environments.Contains("preview"));

        Assert.Null(_on.Problem);
        Assert.NotNull(Table.Find("NAME_ONLY"));
        Assert.All(Table.Environments, environment => Assert.Null(_on.Saved("NAME_ONLY", environment)));
    }

    /// <summary>Undo after Discard, and a change from elsewhere, read the table again while a value is being typed.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Typing_goes_on_where_it_was_when_the_table_is_read_again(bool undoes)
    {
        Table.Type("NEXT_PUBLIC_SITE_URL", "staging", "https://next.acme.dev");

        if (undoes)
        {
            Table.DiscardCommand.Execute(null);
        }

        Table.BeginEdit(_on.Cell("SESSION_SECRET", "prod"));
        Table.EditText!.TypeOver(_started);

        if (undoes)
        {
            _on.Said[^1].Action!.Run();
        }
        else
        {
            Table.Reload();
        }

        if (Table.Editing is null)
        {
            Assert.Equal(_started, _on.Cell("SESSION_SECRET", "prod").Read());
            Table.BeginEdit(_on.Cell("SESSION_SECRET", "prod"));
        }

        Table.EditText!.TypeOver(_whole);
        Table.EndEdit();
        Assert.True(await Table.SaveAllAsync());

        Assert.Equal(_whole, _on.Saved("SESSION_SECRET", "prod"));
        Assert.Equal("https://next.acme.dev", _on.Saved("NEXT_PUBLIC_SITE_URL", "staging"));
    }

    [Fact]
    public async Task What_is_typed_stays_unsaved_when_its_key_is_taken_out_elsewhere()
    {
        Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        Elsewhere(new ProjectTableChange(ProjectTableChangeKind.RemoveKey, "SESSION_SECRET"));

        Table.Reload();

        Assert.Equal("made-up-session-new", Table.Find("SESSION_SECRET")?["prod"].Read());
        Assert.Equal((true, 1), (Table.HasChanges, Table.ChangeCount));
        Assert.True(_on.Cell("SESSION_SECRET", "prod").IsChanged);
        Assert.Null(_on.Saved("SESSION_SECRET", "prod"));
        Assert.True(await Table.SaveAllAsync());
        Assert.Equal("made-up-session-new", _on.Saved("SESSION_SECRET", "prod"));
        Assert.Null(_on.Saved("SESSION_SECRET", "dev"));
    }

    [Fact]
    public async Task A_key_being_added_takes_the_environments_Undo_brings_back()
    {
        Assert.Null(Table.AddEnvironment("preview"));
        Table.DiscardCommand.Execute(null);
        Table.AddKey("NEW_KEY");
        Table.NewKey!.Values["prod"].Load("made-up-new-key");

        _on.Said[^1].Action!.Run();

        Assert.Contains("preview", Table.Environments);
        Table.NewKey!.Values["preview"].Load("made-up-preview");
        Assert.True(Table.FinishNewKey());
        Assert.True(await Table.SaveAllAsync());
        Assert.Equal(("made-up-new-key", "made-up-preview"), (_on.Saved("NEW_KEY", "prod"), _on.Saved("NEW_KEY", "preview")));
    }

    /// <summary>A save ends on its own thread before the window learns of it, and a lock can come between the two.</summary>
    [Fact]
    public Task A_save_that_failed_is_told_once_when_the_lock_comes_before_the_window_learns_of_it() => HeadlessSession.On(async () =>
    {
        using var on = new TableFixture();
        var lost = 0;
        on.Session.NotSavedAtLock += (_, _) => Interlocked.Increment(ref lost);
        on.Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        using var held = LockDuringASaveTests.Held.At(on.Session.Unlocked!, "making", new VaultException("There is not enough space on the disk."));
        var saving = on.Table.SaveAllAsync();
        held.WaitUntilReached();
        held.Release();

        // This thread is the window's, so the save's end waits behind these steps.
#pragma warning disable xUnit1031
        Assert.True(Task.Run(() => on.Session.WritingAsync(() => true), Token).Wait(TimeSpan.FromSeconds(30), Token));
        Assert.True(Task.Run(() => on.Session.Lock(VaultLockReason.Idle), Token).Wait(TimeSpan.FromSeconds(30), Token));
#pragma warning restore xUnit1031
        var toldByTheLock = on.Table.HoldsUnwritten ? 1 : 0;

        Assert.False(await saving);
        Assert.Equal(1, lost + toldByTheLock);
    });

    /// <summary>A save holds what was typed before it began, so a lock during it still loses what was typed since.</summary>
    [Fact]
    public Task A_key_typed_during_a_save_is_not_taken_for_saved() => HeadlessSession.On(async () =>
    {
        using var on = new TableFixture();
        on.Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        on.Table.AddKey(string.Empty);
        using var held = LockDuringASaveTests.Held.At(on.Session.Unlocked!, "writing");
        var saving = on.Table.SaveAllAsync();
        held.WaitUntilReached();
        on.Table.NewKey!.Name = "TYPED_SINCE";
        on.Table.NewKey.Values["prod"].Load("made-up-typed-since");

        Assert.True(on.Table.HoldsUnwritten);

        held.Release();
        await saving;
        Assert.Equal("made-up-session-new", on.Saved("SESSION_SECRET", "prod"));
        Assert.Equal("TYPED_SINCE", on.Table.NewKey!.Name);
        Assert.Null(on.Saved("TYPED_SINCE", "prod"));
    });

    /// <summary>The Add key button and Enter put the row in the table at any time.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_key_added_during_a_save_stays_unsaved(bool succeeds) => HeadlessSession.On(async () =>
    {
        using var on = new TableFixture();
        on.Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        on.Table.AddKey(string.Empty);
        using var held = LockDuringASaveTests.Held.At(on.Session.Unlocked!, "writing", succeeds ? null : new VaultException("There is not enough space on the disk."));
        var saving = on.Table.SaveAllAsync();
        held.WaitUntilReached();
        on.Table.NewKey!.Name = "ADDED_SINCE";
        on.Table.NewKey.Values["prod"].Load("made-up-added-since");
        Assert.True(on.Table.FinishNewKey());
        Assert.True(on.Table.HoldsUnwritten);

        held.Release();
        await saving;

        Assert.Equal("made-up-added-since", on.Table.Find("ADDED_SINCE")?["prod"].Read());
        Assert.Equal(succeeds ? 1 : 2, on.Table.ChangeCount);
        Assert.Null(on.Saved("ADDED_SINCE", "prod"));
    });

    /// <summary>Undo takes back what its own save wrote and nothing written since.</summary>
    [Theory]
    [InlineData("SESSION_SECRET", "prod", "made-up-session-shared")]
    [InlineData("ALGOLIA_APP_ID", "dev", null)]
    public async Task Undo_leaves_a_value_changed_since(string key, string environment, string? before)
    {
        Assert.Equal(before, _on.Saved(key, environment));
        Table.Type(key, environment, "made-up-by-the-save");
        Table.Type("NODE_ENV", "dev", "made-up-beside-it");
        var nodeBefore = _on.Saved("NODE_ENV", "dev");
        Assert.True(await Table.SaveAllAsync());
        Elsewhere(new ProjectTableChange(ProjectTableChangeKind.SetValue, key, environment, "made-up-since"));

        await _on.UndoAsync(() => _on.Cell("NODE_ENV", "dev").Read() == nodeBefore);

        Assert.Equal("made-up-since", _on.Saved(key, environment));
        Assert.Equal(nodeBefore, _on.Saved("NODE_ENV", "dev"));
        Assert.Null(_on.Problem);
    }

    [Fact]
    public async Task Undo_leaves_a_logins_value_changed_since()
    {
        Table.Type("STRIPE_SECRET_KEY", "dev", "made-up-stripe-new");
        Table.Type("NODE_ENV", "dev", "made-up-beside-it");
        Assert.True(await Table.SaveAllAsync());
        var login = _on.Cell("STRIPE_SECRET_KEY", "dev").Saved.Login!;
        Elsewhere(new ProjectTableChange(ProjectTableChangeKind.SetValue, "STRIPE_SECRET_KEY", "dev", "made-up-stripe-since", login));

        await _on.UndoAsync(() => _on.Cell("NODE_ENV", "dev").Read() != "made-up-beside-it");

        Assert.Equal("made-up-stripe-since", _on.Saved("STRIPE_SECRET_KEY", "dev"));
    }

    [Fact]
    public async Task Undo_leaves_a_key_it_added_that_got_another_value_since()
    {
        Table.Type("ADDED_KEY", "dev", "made-up-by-the-save");
        Assert.True(await Table.SaveAllAsync());
        Elsewhere(new ProjectTableChange(ProjectTableChangeKind.SetValue, "ADDED_KEY", "prod", "made-up-since"));

        await _on.UndoAsync(() => Table.Find("ADDED_KEY") is { } key && !key["dev"].HasValue);

        Assert.Equal((null, "made-up-since"), (_on.Saved("ADDED_KEY", "dev"), _on.Saved("ADDED_KEY", "prod")));
    }

    [Fact]
    public async Task What_is_unsaved_goes_on_under_the_projects_new_name()
    {
        using ClipboardCountdown clipboard = new(_on.Clipboard, new ManualClock(AppClock.Start));
        using EnvSetsViewModel sets = new(_on.Session, clipboard, connections: new ProjectConnections { Files = _on.Files });
        sets.OpenCommand.Execute(ProjectTableSample.Shopfront);
        var project = sets.OpenProject!;
        project.Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        project.Table.AddKey("NEW_KEY");
        project.Table.NewKey!.Values["dev"].Load("made-up-new-key");

        project.BeginRenameCommand.Execute(null);
        project.RenameTo = "storefront";
        await project.ConfirmRenameCommand.ExecuteAsync(null);

        var renamed = sets.OpenProject!;
        Assert.Equal("storefront", renamed.Name);
        Assert.Equal("made-up-session-new", renamed.Table.Find("SESSION_SECRET")!["prod"].Read());
        Assert.Equal(("NEW_KEY", "made-up-new-key"), (renamed.Table.NewKey?.Name, renamed.Table.NewKey?.Values["dev"].Compose()));
        Assert.True(await renamed.Table.SaveAllAsync());
        Assert.Equal(("made-up-session-new", "made-up-new-key"), (_on.Saved("SESSION_SECRET", "prod", "storefront"), _on.Saved("NEW_KEY", "dev", "storefront")));
        Assert.Null(_on.Saved("SESSION_SECRET", "prod"));
    }

    [Fact]
    public Task A_save_begun_during_a_rename_writes_under_the_new_name() => HeadlessSession.On(async () =>
    {
        using var on = new TableFixture();
        on.Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        on.Project.BeginRenameCommand.Execute(null);
        on.Project.RenameTo = "storefront";
        using var held = LockDuringASaveTests.Held.At(on.Session.Unlocked!, "writing");
        var renaming = on.Project.ConfirmRenameCommand.ExecuteAsync(null);
        held.WaitUntilReached();
        var saving = on.Table.SaveAllAsync();
        held.Release();
        await renaming;

        Assert.True(await saving);
        Assert.Equal("made-up-session-new", on.Saved("SESSION_SECRET", "prod", "storefront"));
        Assert.Null(on.Saved("SESSION_SECRET", "prod"));
    });

    [Theory]
    [InlineData("not secret")]
    [InlineData("undo")]
    public Task What_is_begun_during_a_rename_writes_under_the_new_name(string begun) => HeadlessSession.On(async () =>
    {
        using var on = new TableFixture();
        var before = on.Saved("SESSION_SECRET", "prod");
        on.Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        Assert.True(await on.Table.SaveAllAsync());
        on.Project.BeginRenameCommand.Execute(null);
        on.Project.RenameTo = "storefront";
        using var held = LockDuringASaveTests.Held.At(on.Session.Unlocked!, "writing");
        var renaming = on.Project.ConfirmRenameCommand.ExecuteAsync(null);
        held.WaitUntilReached();
        var marking = begun == "undo" ? Task.CompletedTask : on.Table.SetNotSecretAsync(on.Table.Find("SESSION_SECRET")!, notSecret: true);

        if (begun == "undo")
        {
            on.Said[^1].Action!.Run();
        }

        held.Release();
        await renaming;
        await marking;

        var expected = begun == "undo" ? before : "made-up-session-new";
        await Eventually.HoldsAsync(() => on.Cell("SESSION_SECRET", "prod").Read() == expected, TimeSpan.FromSeconds(10), "it was not written");
        await on.Session.WritingAsync(() => true);
        Assert.Equal(expected, on.Saved("SESSION_SECRET", "prod", "storefront"));
        Assert.Null(on.Saved("SESSION_SECRET", "prod"));
        Assert.Equal(begun == "not secret", on.Table.Find("SESSION_SECRET")!.IsNotSecret);
    });

    [Fact]
    public async Task An_environment_made_under_a_name_another_had_gets_a_value_of_its_own()
    {
        Table.AddKey("NEW_KEY");
        Table.NewKey!.Values["staging"].Load("made-up-staging");
        _on.Project.BeginRenameEnvironment("staging");
        _on.Project.EnvironmentRenameTo = "qa";
        await _on.Project.ConfirmRenameEnvironmentCommand.ExecuteAsync(null);

        Assert.Null(Table.AddEnvironment("staging"));

        Assert.Equal((true, false), (Table.NewKey.Values["qa"].HasValue, Table.NewKey.Values["staging"].HasValue));
        Table.NewKey.Values["staging"].Load("made-up-other");
        Assert.True(Table.FinishNewKey());
        Assert.Equal(("made-up-staging", "made-up-other"), (_on.Cell("NEW_KEY", "qa").Read(), _on.Cell("NEW_KEY", "staging").Read()));
    }

    /// <summary>A merge can read the table again as soon as a write has ended, before what follows it here.</summary>
    [Fact]
    public async Task An_environment_taken_out_stays_out_when_the_table_is_read_as_the_write_ends()
    {
        Table.Type("SESSION_SECRET", "staging", "made-up-session-new");
        ReadAsTheWriteEnds();

        _on.Project.BeginRemoveEnvironment("staging");
        await _on.Project.ConfirmRemovalCommand.ExecuteAsync(null);

        Assert.Null(_on.Problem);
        Assert.DoesNotContain("staging", Table.Environments);
        Assert.False(Table.HasChanges);
    }

    [Fact]
    public async Task An_environment_keeps_only_its_new_name_when_the_table_is_read_as_the_write_ends()
    {
        Table.Type("SESSION_SECRET", "staging", "made-up-session-new");
        ReadAsTheWriteEnds();

        _on.Project.BeginRenameEnvironment("staging");
        _on.Project.EnvironmentRenameTo = "testing";
        await _on.Project.ConfirmRenameEnvironmentCommand.ExecuteAsync(null);

        Assert.DoesNotContain("staging", Table.Environments);
        Assert.Equal("made-up-session-new", _on.Cell("SESSION_SECRET", "testing").Read());
        Assert.Equal(1, Table.ChangeCount);
    }

    [Theory]
    [InlineData("import")]
    [InlineData("new key")]
    [InlineData("pasted file")]
    public async Task A_key_being_typed_stays_when_something_else_is_begun(string begun)
    {
        Table.AddKey("NEW_KEY");
        Table.NewKey!.Values["prod"].Load("made-up-new-key");

        switch (begun)
        {
            case "import": await _on.Project.CheckAsync("ONE=made-up-1\nTWO=made-up-2\n", null); break;
            case "new key": Table.AddKeyCommand.Execute(null); break;
            default: Assert.True(Table.PasteAsName("ONE=made-up-1\nTWO=made-up-2\n")); break;
        }

        Assert.Equal(("NEW_KEY", "made-up-new-key"), (Table.NewKey?.Name, Table.NewKey?.Values["prod"].Compose()));
    }

    /// <summary>As a cell's, so the environment comes back as an unsaved change.</summary>
    [Fact]
    public async Task A_new_keys_value_stays_when_its_environment_is_taken_out_elsewhere()
    {
        Table.AddKey("NEW_KEY");
        Table.NewKey!.Values["staging"].Load("made-up-new-key");
        using (EnvProjectViewModel elsewhere = new(_on.Session, _on.Project.Clipboard, ProjectTableSample.Shopfront, _ => { }))
        {
            elsewhere.BeginRemoveEnvironment("staging");
            await elsewhere.ConfirmRemovalCommand.ExecuteAsync(null);
            Assert.DoesNotContain("staging", elsewhere.Table.Environments);
        }

        Table.Reload();

        Assert.Contains("staging", Table.Environments);
        Assert.True(Table.FinishNewKey());
        Assert.True(await Table.SaveAllAsync());
        Assert.Equal("made-up-new-key", _on.Saved("NEW_KEY", "staging"));
    }

    // As a merge that ends with the write does.
    private void ReadAsTheWriteEnds() => _on.Session.Saved += (_, _) => Table.Reload();

    // Written to the same vault by another screen or program, with the table not told.
    private void Elsewhere(ProjectTableChange change) =>
        Assert.Equal(WriteOutcome.Saved, _on.Session.Write(
            vault =>
            {
                ProjectTableEdit.Apply(vault, ProjectTableSample.Shopfront, [change]);
                return true;
            },
            changed => changed).Outcome);
}
