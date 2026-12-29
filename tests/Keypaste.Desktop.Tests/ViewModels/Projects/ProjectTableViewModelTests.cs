using System.Collections;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>A project's table: what is typed waits for one Save, reaches its own environment only, and can be taken back.</summary>
[Trait("Level", "UI")]
public sealed class ProjectTableViewModelTests : IDisposable
{
    private readonly TableFixture _on = new();

    private ProjectTableViewModel Table => _on.Table;

    public void Dispose() => _on.Dispose();

    [Fact]
    public async Task What_is_typed_waits_until_one_Save_writes_it_all()
    {
        var written = _on.Written;
        Table.Type("NEXT_PUBLIC_SITE_URL", "staging", "https://next.acme.dev");
        Table.Type("SESSION_SECRET", "prod", "made-up-session-new");

        Assert.Equal(2, Table.ChangeCount);
        Assert.True(_on.Cell("SESSION_SECRET", "prod").IsChanged);
        Assert.False(_on.Cell("SESSION_SECRET", "staging").IsChanged);
        Assert.Equal(written, _on.Written);

        var saves = 0;
        _on.Session.Saved += (_, _) => saves++;
        Assert.True(await Table.SaveAllAsync());

        Assert.Equal(1, saves);
        Assert.False(Table.HasChanges);
        Assert.Equal("https://next.acme.dev", _on.Saved("NEXT_PUBLIC_SITE_URL", "staging"));
        Assert.Equal("made-up-session-new", _on.Saved("SESSION_SECRET", "prod"));
        Assert.Equal("made-up-session-shared", _on.Saved("SESSION_SECRET", "staging"));
        Assert.Equal("Saved 2 changes", _on.Said[^1].Words);
    }

    [Fact]
    public async Task Undo_puts_back_what_a_Save_wrote()
    {
        Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        Table.Type("ALGOLIA_APP_ID", "dev", "made-up-algolia");
        Assert.True(await Table.SaveAllAsync());

        await _on.UndoAsync(() => _on.Table.Find("ALGOLIA_APP_ID") is null);

        Assert.Equal("made-up-session-shared", _on.Saved("SESSION_SECRET", "prod"));
        Assert.Null(_on.Saved("ALGOLIA_APP_ID", "dev"));
        Assert.Null(_on.Problem);
    }

    /// <summary>A mark is written at once, beside what is typed and not saved yet, and Undo takes it back.</summary>
    [Fact]
    public async Task Marking_a_key_leaves_what_waits_for_Save_and_Undo_hides_it_again()
    {
        Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        await Table.SetNotSecretAsync(Table.Find("SENTRY_AUTH_TOKEN")!, notSecret: true);

        Assert.Equal(1, Table.ChangeCount);
        Assert.Equal("made-up-session-new", _on.Cell("SESSION_SECRET", "prod").Read());
        Assert.True(Table.Find("SENTRY_AUTH_TOKEN")!.IsNotSecret);
        Assert.Null(_on.Problem);

        await _on.UndoAsync(() => Table.Find("SENTRY_AUTH_TOKEN") is { IsNotSecret: false });

        Assert.All(Table.Find("SENTRY_AUTH_TOKEN")!.Cells, cell => Assert.True(cell.IsHidden));
        Assert.Equal(1, Table.ChangeCount);
    }

    /// <summary>A mark made on another computer shows the value here while agents here still ask, which the key's menu says and settles.</summary>
    [Fact]
    public async Task A_mark_made_on_another_computer_waits_here_until_the_person_lets_agents_get_it()
    {
        _on.Session.Read(
            vault =>
            {
                _ = _on.Session.ReadAgentRules(vault);
                NotSecretKeys.Mark(vault, ProjectTableSample.Shopfront, "SENTRY_AUTH_TOKEN");
                vault.Save();
                return true;
            },
            false);
        Table.Reload();
        Assert.True(Table.Find("SENTRY_AUTH_TOKEN")!.IsNotSecret);
        Assert.True(Table.WaitsForAgentsHere(Table.Find("SENTRY_AUTH_TOKEN")!));

        await Table.LetAgentsHereAsync(Table.Find("SENTRY_AUTH_TOKEN")!);

        Assert.Null(_on.Problem);
        Assert.False(Table.WaitsForAgentsHere(Table.Find("SENTRY_AUTH_TOKEN")!));
        Assert.Equal("Agents on this computer may get SENTRY_AUTH_TOKEN without asking", _on.Said[^1].Words);
    }

    [Fact]
    public async Task A_key_marked_here_waits_for_nothing_and_making_it_secret_again_says_its_earlier_versions_stay()
    {
        await Table.SetNotSecretAsync(Table.Find("SENTRY_AUTH_TOKEN")!, notSecret: true);
        Assert.False(Table.WaitsForAgentsHere(Table.Find("SENTRY_AUTH_TOKEN")!));

        await Table.SetNotSecretAsync(Table.Find("SENTRY_AUTH_TOKEN")!, notSecret: false);
        Assert.Contains("earlier versions stay readable in other KeePass apps", _on.Said[^1].Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Undoing_Remove_key_brings_its_mark_back()
    {
        Assert.True(Table.Find("NODE_ENV")!.IsNotSecret);
        Table.RemoveKey(Table.Find("NODE_ENV"));
        Assert.True(await Table.SaveAllAsync());
        Assert.Null(Table.Find("NODE_ENV"));

        await _on.UndoAsync(() => _on.Table.Find("NODE_ENV") is { IsNotSecret: true });

        Assert.False(_on.Cell("NODE_ENV", "dev").IsHidden);
    }

    [Fact]
    public void Escape_puts_back_what_the_cell_held()
    {
        var cell = _on.Cell("SESSION_SECRET", "dev");
        Table.BeginEdit(cell);
        Table.EditText!.TypeOver("half");
        Assert.True(cell.IsChanged);

        Table.CancelEdit();

        Assert.False(cell.IsChanged);
        Assert.Equal("made-up-session-dev", cell.Read());
    }

    [Fact]
    public void Typing_the_value_the_vault_has_is_no_change()
    {
        Table.Type("SESSION_SECRET", "dev", "something-else");
        Table.Type("SESSION_SECRET", "dev", "made-up-session-dev");

        Assert.False(Table.HasChanges);
    }

    [Fact]
    public async Task Discard_clears_the_changes_and_Undo_brings_them_back()
    {
        Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        Table.AddKey("LATER_KEY");
        Assert.True(Table.FinishNewKey());
        Table.RemoveKey(Table.Find("NODE_ENV"));
        Assert.Equal(3, Table.ChangeCount);

        Table.DiscardCommand.Execute(null);
        Assert.False(Table.HasChanges);
        Assert.Null(Table.Find("LATER_KEY"));
        Assert.Equal("made-up-session-shared", _on.Cell("SESSION_SECRET", "prod").Read());

        await _on.UndoAsync(() => Table.ChangeCount == 3);
        Assert.Equal("made-up-session-new", _on.Cell("SESSION_SECRET", "prod").Read());
        Assert.True(Table.Find("NODE_ENV")!.IsRemoved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_was_discarded_is_not_offered_once_the_vault_locks_or_the_project_closes(bool locks)
    {
        Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        Table.DiscardCommand.Execute(null);
        var offer = _on.Said[^1].Action!;
        Assert.DoesNotContain(offer, _on.TakenBack);

        if (locks)
        {
            _on.Session.Lock(VaultLockReason.Idle);
        }
        else
        {
            _on.Project.Dispose();
        }

        Assert.Contains(offer, _on.TakenBack);
    }

    /// <summary>A vault can lock with its notice still on screen, and Undo pressed there writes and shows nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Undo_pressed_after_the_vault_locks_does_nothing(bool saves)
    {
        Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        Table.AddKey("LATER_KEY");
        Assert.True(Table.FinishNewKey());

        if (saves)
        {
            Assert.True(await Table.SaveAllAsync());
        }
        else
        {
            Table.DiscardCommand.Execute(null);
        }

        var offer = _on.Said[^1].Action!;
        _on.Session.Lock(VaultLockReason.Idle);
        var (written, writes, shown) = (_on.Written, 0, Table.Rows.Count);
        _on.Session.WritingChanged += (_, _) => writes++;
        offer.Run();

        Assert.Equal((0, written, shown), (writes, _on.Written, Table.Rows.Count));
        Assert.False(Table.HasChanges);
        Assert.Null(_on.Problem);
    }

    /// <summary>A lock lets a write under way finish, so Undo writes back the values it was given and clears them after.</summary>
    [Fact]
    public async Task Undo_writes_its_values_whole_when_the_vault_locks_as_it_writes()
    {
        using ClipboardCountdown clipboard = new(_on.Clipboard, new ManualClock(AppClock.Start));
        var back = PutBack(clipboard);
        var undo = new ReadOnce([back], () => Task.Run(() => _on.Session.Lock(VaultLockReason.Idle)).Wait(TimeSpan.FromSeconds(30)));

        Table.Undoing(undo)!.Run();
        await Eventually.HoldsAsync(() => back.Value!.IsZeroed, TimeSpan.FromSeconds(30), "Undo kept its values");
        await _on.Session.LockFinished;

        Assert.False(_on.Session.IsUnlocked);
        Assert.Equal("made-up-put-back", _on.Saved("SESSION_SECRET", "prod"));
    }

    [Fact]
    public void A_vault_that_locked_as_it_saved_offers_no_Undo_and_keeps_no_value()
    {
        using ClipboardCountdown clipboard = new(_on.Clipboard, new ManualClock(AppClock.Start));
        var back = PutBack(clipboard);
        _on.Session.Lock(VaultLockReason.Idle);

        Assert.Null(Table.Undoing([back]));
        Assert.True(back.Value!.IsZeroed);
    }

    [Fact]
    public void A_cleared_value_is_never_written_as_an_empty_one()
    {
        using ClipboardCountdown clipboard = new(_on.Clipboard, new ManualClock(AppClock.Start));
        var change = PutBack(clipboard);
        Assert.Equal("made-up-put-back", change.Compose().Value);

        change.Dispose();

        Assert.Throws<ObjectDisposedException>(() => change.Compose());
    }

    [Fact]
    public async Task Undo_brings_back_an_added_environment_with_what_was_typed_in_it()
    {
        Assert.Null(Table.AddEnvironment("preview"));
        Table.Type("SESSION_SECRET", "preview", "made-up-preview");
        var changes = Table.ChangeCount;
        Table.DiscardCommand.Execute(null);
        Assert.DoesNotContain("preview", Table.Environments);

        await _on.UndoAsync(() => Table.ChangeCount == changes);

        Assert.All(Table.Keys, key => Assert.Equal(Table.Environments, key.Cells.Select(cell => cell.Environment)));
        Assert.Equal("made-up-preview", _on.Cell("SESSION_SECRET", "preview").Read());
        Assert.True(await Table.SaveAllAsync());
        Assert.Equal("made-up-preview", _on.Saved("SESSION_SECRET", "preview"));
    }

    /// <summary>The window builds its screens again when its own vault locks, and a project of another vault goes on as it was.</summary>
    [Fact]
    public async Task What_is_unsaved_goes_on_in_the_projects_next_screen()
    {
        FakeClipboard windows = new();
        using ClipboardCountdown clipboard = new(windows, new ManualClock(AppClock.Start));
        Assert.Null(Table.AddEnvironment("preview"));
        Table.Type("SESSION_SECRET", "preview", "made-up-preview");
        Table.AddKey("NEW_KEY");
        var typing = Table.NewKey!.Values["preview"];
        typing.Load("made-up-new-key");
        var changes = Table.ChangeCount;
        List<string> said = [];

        var table = _on.Project.HandOverTable();
        Assert.Equal(WriteOutcome.Saved, _on.Session.Write(
            vault =>
            {
                ProjectTableEdit.Apply(vault, ProjectTableSample.Shopfront, [new ProjectTableChange(ProjectTableChangeKind.SetValue, "NODE_ENV", "dev", "made-up-meanwhile")]);
                return true;
            },
            changed => changed).Outcome);

        using EnvProjectViewModel next = new(_on.Session, clipboard, Table.Project, _ => { }, connections: new ProjectConnections { Files = _on.Files, Say = (words, _, _) => said.Add(words) }, table: table);
        _on.Project.Dispose();

        Assert.Same(Table, next.Table);
        Assert.Equal("made-up-meanwhile", _on.Cell("NODE_ENV", "dev").Read());
        Assert.Equal(changes, next.Table.ChangeCount);
        Assert.False(typing.IsZeroed);
        windows.Plant("made-up-pasted");
        await typing.PasteAt(0);
        var draft = _on.Cell("SESSION_SECRET", "preview").Draft!.Value!;
        await draft.PasteAt(0);
        Assert.Equal((0, 2), (_on.Clipboard.ReadCount, windows.ReadCount));
        Assert.Null(Table.AddEnvironment("later"));
        next.Reload();
        await Table.NewKey!.Values["later"].PasteAt(0);
        Assert.Equal((0, 3), (_on.Clipboard.ReadCount, windows.ReadCount));
        Assert.True(await next.Table.SaveAllAsync());
        Assert.NotNull(_on.Saved("SESSION_SECRET", "preview"));
        Assert.NotNull(_on.Saved("NEW_KEY", "preview"));
        Assert.Equal((0, 1), (_on.Said.Count, said.Count));

        next.Table.Type("SESSION_SECRET", "dev", "made-up-later");
        var later = _on.Cell("SESSION_SECRET", "dev").Draft!.Value!;
        next.Dispose();
        Assert.True(later.IsZeroed);
    }

    private static HeldChange PutBack(ClipboardCountdown clipboard) =>
        HeldChange.Writing(new ProjectTableChange(ProjectTableChangeKind.SetValue, "SESSION_SECRET", "prod"), "made-up-put-back", clipboard);

    // Runs an action as a write first reads its changes, which is after it started and before it composes a value.
    private sealed class ReadOnce(IReadOnlyList<HeldChange> changes, Action reading) : IReadOnlyList<HeldChange>
    {
        private Action? _reading = reading;

        public HeldChange this[int index] => changes[index];

        public int Count => changes.Count;

        public IEnumerator<HeldChange> GetEnumerator()
        {
            Interlocked.Exchange(ref _reading, null)?.Invoke();
            return changes.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void The_changes_show_old_and_new_with_secrets_hidden_until_they_are_revealed()
    {
        Table.Type("NEXT_PUBLIC_SITE_URL", "staging", "https://next.acme.dev");
        Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        Table.ShowsChanges = true;

        var site = Table.Changes.Single(change => change.Name == "NEXT_PUBLIC_SITE_URL").Lines.Single();
        Assert.Equal(("https://staging.acme.dev", "https://next.acme.dev"), (site.Before.Text, site.After.Text));
        var secret = Table.Changes.Single(change => change.Name == "SESSION_SECRET").Lines.Single();
        Assert.Equal((Mask.Stored, Mask.Stored), (secret.Before.Text, secret.After.Text));

        Table.RevealChanges();
        secret = Table.Changes.Single(change => change.Name == "SESSION_SECRET").Lines.Single();
        Assert.Equal(("made-up-session-shared", "made-up-session-new"), (secret.Before.Text, secret.After.Text));

        Table.ShowsChanges = false;
        Assert.Empty(Table.Changes);
        Assert.False(Table.RevealsChanges);
    }

    [Fact]
    public async Task A_logins_value_names_every_place_first_and_changes_in_each()
    {
        var dev = _on.Cell("RESEND_API_KEY", "dev");
        Table.BeginEdit(dev);
        Assert.Contains("Resend", Table.AlsoChanges, StringComparison.Ordinal);
        Assert.Contains("staging", Table.AlsoChanges, StringComparison.Ordinal);
        Assert.DoesNotContain("prod", Table.AlsoChanges, StringComparison.Ordinal);

        Table.EditText!.TypeOver("made-up-resend-new");
        Table.EndEdit();
        Assert.Equal("made-up-resend-new", _on.Cell("RESEND_API_KEY", "staging").Read());
        Assert.False(_on.Cell("RESEND_API_KEY", "prod").IsChanged);

        Assert.True(await Table.SaveAllAsync());
        Assert.Equal("made-up-resend-new", _on.Saved("RESEND_API_KEY", "dev"));
        Assert.Equal("made-up-resend-new", _on.Saved("RESEND_API_KEY", "staging"));
        Assert.Equal("made-up-resend-prod", _on.Saved("RESEND_API_KEY", "prod"));
        Assert.Equal("Resend", _on.Cell("RESEND_API_KEY", "dev").LoginName);
    }

    [Fact]
    public void A_logins_value_used_in_another_project_names_it_too()
    {
        Table.BeginEdit(_on.Cell("STRIPE_SECRET_KEY", "dev"));

        Assert.Contains("billing dev", Table.AlsoChanges, StringComparison.Ordinal);
    }

    [Fact]
    public void Emptying_a_logins_value_changes_that_environment_alone()
    {
        var dev = _on.Cell("RESEND_API_KEY", "dev");
        Table.BeginEdit(dev);

        while (Table.EditText!.HasValue)
        {
            Table.EditText.RemoveAt(Table.EditText.MaskedLength - 1, 1);
        }

        Table.EndEdit();

        Assert.False(dev.HasValue);
        Assert.False(_on.Cell("RESEND_API_KEY", "staging").IsChanged);
        Assert.Equal("made-up-resend-key", _on.Cell("RESEND_API_KEY", "staging").Read());
    }

    /// <summary>A login in the project by its own tag is under the project's agent rules by that tag, so Undo brings the tag back, not the value alone.</summary>
    [Theory]
    [InlineData("remove one")]
    [InlineData("remove both")]
    [InlineData("use another")]
    [InlineData("remove one and use another")]
    public async Task Undo_puts_a_login_back_in_the_project_by_the_tag_it_had(string change)
    {
        using var on = new TableFixture(seed: vault => TagResend(vault));
        var before = Project(on);

        switch (change)
        {
            case "use another":
                UseStripe(on, "MAIL_KEY");
                break;
            case "remove one and use another":
                on.Table.RemoveKey(on.Table.Find("MAIL_KEY")!);
                UseStripe(on, "MAIL_REGION");
                break;
            case "remove both":
                on.Table.RemoveKey(on.Table.Find("MAIL_KEY")!);
                on.Table.RemoveKey(on.Table.Find("MAIL_REGION")!);
                break;
            default:
                on.Table.RemoveKey(on.Table.Find("MAIL_KEY")!);
                break;
        }

        Assert.True(await on.Table.SaveAllAsync());
        Assert.Empty(Tags(on));

        await on.UndoAsync(() => on.Table.Find("MAIL_KEY")?["prod"].LoginName == "Resend");

        Assert.Equal([_prodTag], Tags(on));
        Assert.Equal(before, Project(on));
        Assert.Equal("made-up-mail", on.Saved("MAIL_KEY", "prod"));
        Assert.Equal("made-up-region", on.Saved("MAIL_REGION", "prod"));
        Assert.Null(on.Problem);
    }

    /// <summary>The login's tag gives all its values, so once another was replaced here it can't come back without a clash, and Undo says which key it left.</summary>
    [Fact]
    public async Task Undo_leaves_a_login_out_and_says_so_when_another_of_its_values_was_replaced_since()
    {
        using var on = new TableFixture(seed: vault => TagResend(vault));
        on.Table.RemoveKey(on.Table.Find("MAIL_KEY")!);
        Assert.True(await on.Table.SaveAllAsync());
        var first = on.Said[^1].Action!;
        UseStripe(on, "MAIL_REGION");
        Assert.True(await on.Table.SaveAllAsync());

        first.Run();
        await Eventually.HoldsAsync(() => on.Problem is not null, TimeSpan.FromSeconds(10), "Undo said nothing");

        Assert.Equal("Undo couldn't put all of MAIL_KEY back. The project's values were changed after that save.", on.Problem);
        Assert.Empty(Tags(on));
        Assert.Null(on.Saved("MAIL_KEY", "prod"));
        Assert.Equal("made-up-stripe-secret", on.Saved("MAIL_REGION", "prod"));
    }

    /// <summary>A value typed since into the login itself is the login's, so its tag brings that one.</summary>
    [Fact]
    public async Task Undo_brings_a_login_back_with_what_was_typed_into_it_since()
    {
        using var on = new TableFixture(seed: vault => TagResend(vault));
        on.Table.RemoveKey(on.Table.Find("MAIL_KEY")!);
        Assert.True(await on.Table.SaveAllAsync());
        var first = on.Said[^1].Action!;
        on.Table.Type("MAIL_REGION", "prod", "made-up-later");
        Assert.True(await on.Table.SaveAllAsync());

        first.Run();
        await Eventually.HoldsAsync(() => on.Table.Find("MAIL_KEY")?["prod"].HasValue == true, TimeSpan.FromSeconds(10), "it was not taken back");
        await on.Session.WritingAsync(() => true);

        Assert.Equal([_prodTag], Tags(on));
        Assert.Equal(("made-up-mail", "made-up-later"), (on.Saved("MAIL_KEY", "prod"), on.Saved("MAIL_REGION", "prod")));
        Assert.Null(on.Problem);
    }

    /// <summary>One of the project's own items and a login both gave the key, and the person picked one. Undo brings both back as themselves, so the pick holds again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Undo_puts_back_an_own_item_and_a_login_that_both_gave_a_key(bool picksOwn)
    {
        using var on = new TableFixture(seed: vault =>
        {
            TagResend(vault, "SESSION_SECRET");
            var own = vault.ReadEnvSnapshot().Entries.Single(entry => entry.IsTaggedInto("shopfront", "prod") && entry.FieldNames.Contains("SESSION_SECRET") && entry.Name.Title != "Resend");
            Assert.True(ProjectRecords.Pick(vault, "shopfront", "prod", picksOwn ? own.Name with { Uuid = own.Uuid } : ProjectTableSample.Resend, "SESSION_SECRET"));
        });
        var picked = picksOwn ? "made-up-session-shared" : "made-up-mail";
        var before = Project(on);
        Assert.Equal(picked, on.Saved("SESSION_SECRET", "prod"));
        on.Table.RemoveKey(on.Table.Find("SESSION_SECRET")!);

        Assert.True(await on.Table.SaveAllAsync());

        await on.UndoAsync(() => on.Table.Find("SESSION_SECRET")?["prod"].HasValue == true);

        Assert.Equal(before, Project(on));
        Assert.Equal(picked, on.Saved("SESSION_SECRET", "prod"));
        Assert.Null(on.Problem);
    }

    /// <summary>An item too large for its history can't have a removed field back as it was, and written again the key would answer without the clash, so no Undo is offered and the notice says why.</summary>
    [Fact]
    public async Task A_key_several_items_gave_offers_no_Undo_where_one_cannot_come_back()
    {
        using var on = new TableFixture(seed: vault =>
        {
            TagResend(vault, "SESSION_SECRET");
            var own = vault.ReadEnvSnapshot().Entries.Single(entry => entry.IsTaggedInto("shopfront", "prod") && entry.FieldNames.Contains("SESSION_SECRET") && entry.Name.Title != "Resend");
            TooLargeForHistory.Make(vault, own.Name with { Uuid = own.Uuid });
        });
        on.Table.RemoveKey(on.Table.Find("SESSION_SECRET")!);

        Assert.True(await on.Table.SaveAllAsync());

        var (_, details, action) = on.Said[^1];
        Assert.Null(action);
        Assert.Equal("This can't be undone: several items gave SESSION_SECRET its value.", details);
    }

    /// <summary>Two logins gave the key: both come back, with the person's pick of one, or with the clash where none was picked.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Undo_puts_back_every_login_that_gave_a_key(bool picked)
    {
        using var on = new TableFixture(seed: vault =>
        {
            TagResend(vault);
            vault.SetFields(ProjectTableSample.Stripe, [new FieldWrite("MAIL_KEY", "made-up-other")]);
            Assert.True(vault.AddTag(ProjectTableSample.Stripe, _prodTag));

            if (picked)
            {
                Assert.True(ProjectRecords.Pick(vault, "shopfront", "prod", ProjectTableSample.Stripe, "MAIL_KEY"));
            }
        });
        var before = Project(on);
        var value = on.Saved("MAIL_KEY", "prod");
        Assert.Equal(picked ? "made-up-other" : null, value);
        on.Table.RemoveKey(on.Table.Find("MAIL_KEY")!);
        Assert.True(await on.Table.SaveAllAsync());
        Assert.NotEqual(before, Project(on));

        await on.UndoAsync(() => on.Table.Find("MAIL_KEY") is { } key && key["prod"].HasValue);

        Assert.Equal(before, Project(on));
        Assert.Equal(value, on.Saved("MAIL_KEY", "prod"));
        Assert.Equal(!picked, on.Cell("MAIL_KEY", "prod").Saved.IsOnSeveralItems);
    }

    /// <summary>An item in the project's own folder that two environments share leaves one by its tag, as a login does, so Undo puts that tag back; taken out of both it is gone, and its value returns to both.</summary>
    [Theory]
    [InlineData("type over")]
    [InlineData("remove value")]
    [InlineData("remove key")]
    public async Task Undo_puts_an_item_two_environments_share_back_in_both(string change)
    {
        var shared = new EntryName(EnvConvention.GroupPath("shopfront"), "shared");
        using var on = new TableFixture(seed: vault =>
        {
            vault.CreateVariableItem(shared, "env:shopfront", new FieldWrite("SHARED_TOKEN", "made-up-shared"));
            Assert.True(vault.AddTag(shared, _prodTag));
        });
        var before = Project(on);

        switch (change)
        {
            case "type over":
                on.Table.Type("SHARED_TOKEN", "prod", "made-up-own");
                break;
            case "remove value":
                on.Table.Clear(on.Cell("SHARED_TOKEN", "prod"));
                break;
            default:
                on.Table.RemoveKey(on.Table.Find("SHARED_TOKEN")!);
                break;
        }

        Assert.True(await on.Table.SaveAllAsync());

        await on.UndoAsync(() => on.Table.Find("SHARED_TOKEN") is { } key && key["prod"].HasValue && key["dev"].HasValue && !key["prod"].IsChanged);

        Assert.Equal(("made-up-shared", "made-up-shared"), (on.Saved("SHARED_TOKEN", "dev"), on.Saved("SHARED_TOKEN", "prod")));
        Assert.Null(on.Problem);

        if (change != "remove key")
        {
            Assert.Equal(before, Project(on));
            using var read = on.Session.Read();
            Assert.Equal(["env:shopfront", _prodTag], read.Vault!.Tags(shared)!.Order(StringComparer.Ordinal));
        }
    }

    /// <summary>The item an Undo would put back may have lost the value since. A value of the project's own is then written again, and one that was a login's leaves what replaced it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Undo_never_takes_a_replacement_out_for_an_item_that_lost_the_value(bool own)
    {
        var item = own ? new EntryName(EnvConvention.GroupPath("shopfront"), "shared") : ProjectTableSample.Resend;
        using var on = new TableFixture(seed: vault =>
        {
            if (own)
            {
                vault.CreateVariableItem(item, "env:shopfront", new FieldWrite("SHARED_TOKEN", "made-up-shared"));
                vault.EditItem(item, new ItemEdit { Notes = "made-up-notes" });
            }
            else
            {
                vault.SetFields(item, [new FieldWrite("SHARED_TOKEN", "made-up-shared")]);
            }

            Assert.True(vault.AddTag(item, _prodTag));
        });

        // Typing over a login's value would change the login itself.
        if (own)
        {
            on.Table.Type("SHARED_TOKEN", "prod", "made-up-own");
        }
        else
        {
            UseStripe(on, "SHARED_TOKEN");
        }

        Assert.True(await on.Table.SaveAllAsync());
        var first = on.Said[^1].Action!;
        var replacement = on.Saved("SHARED_TOKEN", "prod");
        Assert.Equal(own ? "made-up-own" : "made-up-stripe-secret", replacement);
        Assert.True((await on.Session.WriteAsync(vault => vault.RemoveField(item, "SHARED_TOKEN"), removed => removed)).Value);

        first.Run();
        await Eventually.HoldsAsync(() => on.Saved("SHARED_TOKEN", "prod") != replacement || on.Problem is not null, TimeSpan.FromSeconds(10), "the undo did nothing");
        await on.Session.WritingAsync(() => true);

        Assert.Equal(own ? "made-up-shared" : replacement, on.Saved("SHARED_TOKEN", "prod"));
        Assert.Equal(own ? "SHARED_TOKEN is back in a new item. It lost its field type and what you set for agents on the old item, so set those again." : "Undo couldn't put all of SHARED_TOKEN back. The project's values were changed after that save.", on.Problem);
    }

    /// <summary>Undo brings a removed value back in the item it was in: same ID, which a Never for that item names, and same type. Where the item is gone for good, it says what is lost.</summary>
    [Theory]
    [InlineData("the key", "one environment")]
    [InlineData("the value", "one environment")]
    [InlineData("the key", "two environments")]
    [InlineData("the key", "other things in the item")]
    [InlineData("the key", "two environments and other things in the item")]
    [InlineData("the key", "deleted for good since")]
    public async Task Undo_brings_a_removed_value_back_in_its_own_item(string removed, string holding)
    {
        var item = new EntryName(EnvConvention.GroupPath("shopfront"), "LOGIN_CODE");
        var isShared = holding.StartsWith("two", StringComparison.Ordinal);
        using var on = new TableFixture(seed: vault =>
        {
            vault.CreateVariableItem(item, _prodTag, new FieldWrite("LOGIN_CODE", _setupKey, Type: FieldType.OneTimeCode));

            if (holding.EndsWith("other things in the item", StringComparison.Ordinal))
            {
                Assert.True(vault.SetFields(item, [new FieldWrite("LOGIN_REGION", "made-up-region")]));
            }

            if (isShared)
            {
                Assert.True(vault.AddTag(item, "env:shopfront"));
            }
        });
        var before = Project(on);
        var held = Held();
        Assert.Equal(FieldType.OneTimeCode, held.Type);

        if (removed == "the key")
        {
            on.Table.RemoveKey(on.Table.Find("LOGIN_CODE")!);
        }
        else
        {
            on.Table.Clear(on.Cell("LOGIN_CODE", "prod"));
        }

        Assert.True(await on.Table.SaveAllAsync());
        Assert.Null(on.Saved("LOGIN_CODE", "prod"));
        var isGone = holding == "deleted for good since";

        if (isGone)
        {
            Assert.True((await on.Session.WriteAsync(vault => vault.PurgeRecycled(vault.ReadRecycled().Single(entry => entry.Title == "LOGIN_CODE").Id), purged => purged)).Value);
        }

        await on.UndoAsync(() => on.Table.Find("LOGIN_CODE")?["prod"].HasValue == true);

        Assert.Equal(_setupKey, on.Saved("LOGIN_CODE", "prod"));
        Assert.Equal(isShared ? _setupKey : null, on.Saved("LOGIN_CODE", "dev"));
        Assert.Equal(before, Project(on));

        if (isGone)
        {
            Assert.NotEqual(held.Uuid, Held().Uuid);
            Assert.Equal("LOGIN_CODE is back in a new item. It lost its field type and what you set for agents on the old item, so set those again.", on.Problem);
            return;
        }

        Assert.Equal(held, Held());
        Assert.Null(on.Problem);

        (string? Uuid, FieldType Type) Held()
        {
            using var read = on.Session.Read();
            return (read.Vault!.EntryUuid(item), read.Vault.TypeOfCustom(item, "LOGIN_CODE"));
        }
    }

    private static void UseStripe(TableFixture on, string key) =>
        new LoginPickerViewModel(on.Table, on.Cell(key, "prod"), () => { }).Logins.Single(login => login.Title == "Stripe")
            .Fields.Single(field => field.Name == "Secret key").Use.Execute(null);

    private const string _prodTag = "env:shopfront:prod";

    private static void TagResend(Vault vault, string key = "MAIL_KEY")
    {
        vault.SetFields(ProjectTableSample.Resend, [new FieldWrite(key, "made-up-mail"), new FieldWrite("MAIL_REGION", "made-up-region")]);
        Assert.True(vault.AddTag(ProjectTableSample.Resend, _prodTag));
    }

    private static IReadOnlyList<string> Tags(TableFixture on)
    {
        using var read = on.Session.Read();
        return read.Vault!.Tags(ProjectTableSample.Resend)!;
    }

    // Every item the project has in prod, so nothing made on the way is left behind.
    private static List<string> Project(TableFixture on)
    {
        using var read = on.Session.Read();
        var vault = read.Vault!;
        return [.. vault.ReadTags().Where(entry => entry.Tags.Contains(_prodTag)).Select(entry => entry.Name.Title).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public async Task A_field_of_a_login_fills_a_missing_cell_and_stays_the_logins()
    {
        var picker = new LoginPickerViewModel(Table, _on.Cell("STRIPE_SECRET_KEY", "prod"), () => { });
        var open = Assert.Single(picker.Logins, login => login.IsOpen);
        Assert.Equal("Stripe", open.Title);

        open.Fields.Single(field => field.Name == "Secret key").Use.Execute(null);

        Assert.Equal("Stripe", _on.Cell("STRIPE_SECRET_KEY", "prod").LoginName);
        Assert.True(await Table.SaveAllAsync());
        Assert.Equal("made-up-stripe-secret", _on.Saved("STRIPE_SECRET_KEY", "prod"));
        Assert.Equal("Stripe", _on.Cell("STRIPE_SECRET_KEY", "prod").LoginName);
    }

    [Fact]
    public void The_filters_leave_the_keys_with_a_value_missing_and_those_with_the_same_secret()
    {
        Table.ChooseCommand.Execute(TableFilter.Missing);
        Assert.Equal(["STRIPE_SECRET_KEY", "STRIPE_WEBHOOK_SECRET"], Table.Rows.Select(row => row.Name));
        Assert.Equal(2, Table.MissingCount);

        // A row stays under the hand that filled it, until the filter is chosen again.
        Table.Type("STRIPE_SECRET_KEY", "prod", "made-up-stripe-prod");
        Assert.Equal(1, Table.MissingCount);
        Assert.Equal(2, Table.Rows.Count);
        Table.ChooseCommand.Execute(TableFilter.Missing);
        Assert.Equal(["STRIPE_WEBHOOK_SECRET"], Table.Rows.Select(row => row.Name));

        Table.ChooseCommand.Execute(TableFilter.SameSecret);
        Assert.Equal(["RESEND_API_KEY", "SESSION_SECRET"], Table.Rows.Select(row => row.Name));
        Assert.Equal(["prod"], _on.Cell("SESSION_SECRET", "staging").SameAs);
        Assert.Empty(_on.Cell("SESSION_SECRET", "dev").SameAs);

        // The same setting in two places is no mistake.
        Assert.Empty(_on.Cell("NODE_ENV", "staging").SameAs);
    }

    [Fact]
    public void Find_reads_names_and_settings_and_never_a_secret()
    {
        Table.Query = "session";
        Assert.Equal(["SESSION_SECRET"], Table.Rows.Select(row => row.Name));

        Table.Query = "shop.acme.dev";
        Assert.Equal(["NEXT_PUBLIC_SITE_URL"], Table.Rows.Select(row => row.Name));

        Table.Query = "made-up-session";
        Assert.Empty(Table.Rows);

        Table.Query = "algolia_app_id";
        Assert.Equal("ALGOLIA_APP_ID", Table.OfferedName);
    }

    [Fact]
    public void One_environment_shows_alone_and_a_hidden_one_loses_its_column_only()
    {
        Table.ShowOnly("prod");
        Assert.Equal(["prod"], Table.Shown);

        Table.ShowEvery();
        Table.ToggleColumn("staging");
        Assert.Equal(["dev", "prod"], Table.Shown);
        Assert.Equal(["dev", "staging", "prod"], Table.Environments);

        Table.ToggleColumn("dev");
        Table.ToggleColumn("prod");
        Assert.Equal(["prod"], Table.Shown);
    }

    [Fact]
    public async Task A_new_key_takes_a_value_for_each_environment_and_leaves_the_rest_missing()
    {
        Table.AddKey("ALGOLIA_APP_ID");
        var adding = Table.NewKey!;
        Assert.False(adding.IsSame);
        adding.ValueFor("dev").TypeOver("made-up-dev");
        adding.ValueFor("prod").TypeOver("made-up-prod");
        Assert.True(Table.FinishNewKey());

        Assert.Equal(1, Table.ChangeCount);
        Assert.Equal("ALGOLIA_APP_ID", Table.Rows[0].Name);
        Assert.True(await Table.SaveAllAsync());

        Assert.Equal("made-up-dev", _on.Saved("ALGOLIA_APP_ID", "dev"));
        Assert.Null(_on.Saved("ALGOLIA_APP_ID", "staging"));
        Assert.Equal("made-up-prod", _on.Saved("ALGOLIA_APP_ID", "prod"));
    }

    [Fact]
    public async Task Same_in_all_gives_every_environment_the_first_value_and_no_link_between_them()
    {
        Table.AddKey("ALGOLIA_APP_ID");
        Table.NewKey!.IsSame = true;
        Table.NewKey.ValueFor("prod").TypeOver("made-up-same");
        Assert.True(await Table.SaveAllAsync());
        Assert.All(Table.Environments, environment => Assert.Equal("made-up-same", _on.Saved("ALGOLIA_APP_ID", environment)));

        Assert.True(await _on.Project.SaveAsync("prod", "ALGOLIA_APP_ID", "made-up-own"));

        Assert.Equal("made-up-same", _on.Saved("ALGOLIA_APP_ID", "dev"));
        Assert.Equal("made-up-own", _on.Saved("ALGOLIA_APP_ID", "prod"));
    }

    [Theory]
    [InlineData("session_secret", "SESSION_SECRET is already here")]
    [InlineData("NOT A NAME", null)]
    [InlineData("", null)]
    public void A_name_that_is_taken_or_no_program_can_read_says_so_and_adds_nothing(string name, string? words)
    {
        Table.AddKey(name);
        Table.NewKey!.ValueFor("dev").TypeOver("x");

        Assert.False(Table.FinishNewKey());

        Assert.NotNull(Table.NewKey.Problem);
        Assert.StartsWith(words ?? string.Empty, Table.NewKey.Problem, StringComparison.Ordinal);
        Assert.False(Table.HasChanges);
    }

    [Fact]
    public async Task A_new_key_with_no_value_keeps_its_name_and_invents_none()
    {
        Table.AddKey("LATER_KEY");
        Assert.True(await Table.SaveAllAsync());

        Assert.All(_on.Table.Find("LATER_KEY")!.Cells, cell => Assert.False(cell.HasValue));
        Assert.DoesNotContain(EnvResolution.List(_on.Session.Unlocked!, "shopfront", "dev").Variables, variable => variable.Key == "LATER_KEY");
    }

    [Fact]
    public async Task Generate_shows_a_secret_that_Use_puts_in_the_cell_and_an_earlier_value_can_come_back()
    {
        var cell = _on.Cell("SESSION_SECRET", "dev");
        Table.Generate(cell);
        var made = _on.Project.GeneratorPopover!.Reveal();
        Assert.Equal("made-up-session-dev", cell.Read());
        Assert.False(Table.HasChanges);

        await _on.Project.GeneratorPopover.UseCommand.ExecuteAsync(null);
        Assert.Null(_on.Project.GeneratorPopover);
        cell = _on.Cell("SESSION_SECRET", "dev");
        Assert.Equal(made, cell.Read());
        Assert.True(cell.IsChanged);
        Assert.Equal("made-up-session-dev", _on.Saved("SESSION_SECRET", "dev"));
        Assert.True(await Table.SaveAllAsync());
        Assert.Equal(made, _on.Saved("SESSION_SECRET", "dev"));

        cell = _on.Cell("SESSION_SECRET", "dev");
        var earlier = Table.EarlierOf(cell);
        Assert.Equal("made-up-session-dev", earlier[0].Value);
        Table.UseEarlier(cell, earlier[0]);
        Assert.Equal("made-up-session-dev", cell.Read());
        Assert.True(cell.IsChanged);
    }

    [Fact]
    public void Closing_the_generator_leaves_the_cell_as_it_was()
    {
        Table.Generate(_on.Cell("SESSION_SECRET", "dev"));
        _on.Project.GeneratorPopover!.CancelCommand.Execute(null);

        Assert.Null(_on.Project.GeneratorPopover);
        Assert.False(Table.HasChanges);
    }

    [Fact]
    public async Task Generating_a_logins_value_starts_from_its_settings_and_changes_every_place_that_uses_it()
    {
        Assert.Equal(WriteOutcome.Saved, _on.Session.Write(vault => vault.RememberGeneratorSettings(ProjectTableSample.Resend, SecretRecipe.For(PasswordRecipe.Default with { Length = 41 })), _ => true).Outcome);

        Table.Generate(_on.Cell("RESEND_API_KEY", "dev"));
        var made = _on.Project.GeneratorPopover!.Reveal();
        Assert.Equal(41, made!.Length);
        await _on.Project.GeneratorPopover.UseCommand.ExecuteAsync(null);

        Assert.Equal(made, _on.Cell("RESEND_API_KEY", "dev").Read());
        Assert.Equal(made, _on.Cell("RESEND_API_KEY", "staging").Read());
        Assert.False(_on.Cell("RESEND_API_KEY", "prod").IsChanged);
    }

    [Fact]
    public async Task Generate_fills_a_new_keys_value_and_no_other()
    {
        Table.AddKey("NEW_SECRET");
        Table.GenerateForNewKey("staging");
        var made = _on.Project.GeneratorPopover!.Reveal();
        await _on.Project.GeneratorPopover.UseCommand.ExecuteAsync(null);

        Assert.Equal(made, Table.NewKey!.ValueFor("staging").Compose());
        Assert.False(Table.NewKey.ValueFor("dev").HasValue);
    }

    [Fact]
    public void Locking_closes_the_generator()
    {
        Table.Generate(_on.Cell("SESSION_SECRET", "dev"));
        _on.Session.Lock(VaultLockReason.Manual);
        _on.Project.Reload();

        Assert.Null(_on.Project.GeneratorPopover);
    }

    [Fact]
    public async Task A_value_removed_leaves_its_key_and_a_key_removed_goes_everywhere()
    {
        Table.Clear(_on.Cell("SENTRY_AUTH_TOKEN", "staging"));
        Table.RemoveKey(Table.Find("REVIEWS_ENABLED"));
        Assert.Equal(2, Table.ChangeCount);
        Assert.NotNull(Table.Find("REVIEWS_ENABLED"));

        Assert.True(await Table.SaveAllAsync());

        Assert.Null(_on.Saved("SENTRY_AUTH_TOKEN", "staging"));
        Assert.Equal("made-up-sentry-dev", _on.Saved("SENTRY_AUTH_TOKEN", "dev"));
        Assert.Null(Table.Find("REVIEWS_ENABLED"));
        Assert.All(Table.Environments, environment => Assert.Null(_on.Saved("REVIEWS_ENABLED", environment)));
    }

    [Fact]
    public void Two_values_of_several_lines_are_told_apart_and_say_there_is_more()
    {
        var (staging, prod) = (_on.Cell("JWT_SIGNING_KEY", "staging"), _on.Cell("JWT_SIGNING_KEY", "prod"));

        Assert.Equal(4, staging.MoreLines);
        Assert.Empty(staging.SameAs);
        Assert.NotEqual(staging.Mark, prod.Mark);
        Assert.Contains("4 more lines", staging.Label, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_environment_added_is_a_change_until_it_is_saved_with_nothing_in_it()
    {
        Assert.NotNull(Table.AddEnvironment("staging"));
        Assert.NotNull(Table.AddEnvironment("not a name"));
        Assert.Null(Table.AddEnvironment("preview"));
        Assert.Equal(1, Table.ChangeCount);

        Assert.True(await Table.SaveAllAsync());

        Assert.Contains("preview", Table.Environments);
        Assert.True(Table.IsSaved("preview"));
        Assert.All(Table.Keys, key => Assert.False(key["preview"].HasValue));
    }

    [Fact]
    public void A_lock_saves_nothing_and_clears_what_was_typed()
    {
        Table.BeginEdit(_on.Cell("SESSION_SECRET", "dev"));
        var typing = Table.EditText!;
        typing.TypeOver("half-typed");
        Table.EndEdit();
        var kept = _on.Cell("SESSION_SECRET", "dev").Draft!.Value!;

        _on.Session.Lock(VaultLockReason.Idle);
        _on.Project.Dispose();

        Assert.True(typing.IsZeroed);
        Assert.True(kept.IsZeroed);
        Assert.Equal("made-up-session-dev", _on.Saved("SESSION_SECRET", "dev"));
    }

    [Fact]
    public async Task A_save_that_is_refused_keeps_every_change()
    {
        Table.Type("SESSION_SECRET", "dev", "made-up-new");
        _on.Session.Lock(VaultLockReason.Idle);

        Assert.False(await Table.SaveAllAsync());

        Assert.NotNull(_on.Problem);
        Assert.True(Table.HasChanges);
    }

    [Fact]
    public async Task A_copy_goes_to_the_clipboard_as_a_secret()
    {
        await Table.CopyAsync(_on.Cell("SESSION_SECRET", "dev"));

        await Eventually.HoldsAsync(() => _on.Clipboard.Content == "made-up-session-dev", TimeSpan.FromSeconds(5), "it was not copied");
        Assert.True(_on.Clipboard.ContentWasSetAsASecret);
    }

    private const string _setupKey = "JBSWY3DPEHPK3PXP";

    /// <summary>A one-time code's cell copies and shows its current code, as its item's page does, wherever the setup key is kept; editing it still holds the setup key.</summary>
    [Theory]
    [InlineData("the project's own")]
    [InlineData("a link to a login")]
    [InlineData("a login in the project")]
    [InlineData("a login chosen, not saved")]
    [InlineData("a login chosen, then typed over")]
    [InlineData("a login another copy marked a secret")]
    public async Task A_one_time_code_gives_its_current_code_and_never_its_setup_key(string from)
    {
        using var on = new TableFixture(seed: vault =>
        {
            var login = ProjectTableSample.Resend with { Uuid = vault.EntryUuid(ProjectTableSample.Resend) };
            vault.SetFields(login, [new FieldWrite("Setup", _setupKey, Type: from == "a login another copy marked a secret" ? FieldType.Secret : FieldType.OneTimeCode)]);

            switch (from)
            {
                case "the project's own":
                    vault.CreateVariableItem(new EntryName(EnvConvention.GroupPath("shopfront"), "LOGIN_CODE"), "env:shopfront", new FieldWrite("LOGIN_CODE", _setupKey, Type: FieldType.OneTimeCode));
                    break;
                case "a link to a login":
                    ProjectTableSample.Apply(vault, "shopfront", [ProjectTableSample.From("LOGIN_CODE", "dev", ProjectTableSample.Resend, "Setup")]);
                    break;
                case "a login in the project":
                    vault.SetFields(login, [new FieldWrite("LOGIN_CODE", _setupKey, Type: FieldType.OneTimeCode)]);
                    Assert.True(vault.AddTag(login, "env:shopfront"));
                    break;
                default:
                    ProjectTableSample.Apply(vault, "shopfront", [.. ProjectTableSample.Key(["dev"], "LOGIN_CODE", "made-up")]);
                    break;
            }
        });

        var setupKey = _setupKey;

        if (from is "a login chosen, not saved" or "a login chosen, then typed over" or "a login another copy marked a secret")
        {
            if (from == "a login another copy marked a secret")
            {
                using var knowing = on.Session.Read();
                knowing.Vault!.Types.Load(new Dictionary<string, FieldType> { [Core.Agents.AgentRules.RecordKey(knowing.Vault.EntryUuid(ProjectTableSample.Resend)!, "Setup")] = FieldType.OneTimeCode }, full: false);
            }

            using (var read = on.Session.Read())
            {
                on.Table.UseLogin(on.Cell("LOGIN_CODE", "dev"), new ProjectLogin(ProjectTableSample.Resend with { Uuid = read.Vault!.EntryUuid(ProjectTableSample.Resend) }, "Setup"));
            }
        }

        if (from == "a login chosen, then typed over")
        {
            setupKey = "KRSXG5CTMVRXEZLU";
            on.Table.Type("LOGIN_CODE", "dev", setupKey);
        }

        using var spec = Core.Totp.TotpSpec.FromField(setupKey, "Setup", out _);
        var code = spec!.Code(on.Session.Clock).Value;
        var cell = on.Cell("LOGIN_CODE", "dev");

        Assert.Equal(code, cell.Reveal());
        await on.Table.CopyAsync(cell);

        await Eventually.HoldsAsync(() => on.Clipboard.Content is not null, TimeSpan.FromSeconds(5), "it was not copied");
        Assert.Equal(code, on.Clipboard.Content);
        Assert.True(on.Clipboard.ContentWasSetAsASecret);
        Assert.Null(on.Problem);

        on.Table.ShowsChanges = true;
        on.Table.RevealChangesCommand.Execute(null);
        Assert.All(on.Table.Changes.SelectMany(change => change.Lines), line => Assert.True(line.After.IsMasked));

        on.Table.BeginEdit(cell);
        Assert.Equal(_setupKey.Length, on.Table.EditText!.MaskedLength);
        on.Table.EndEdit();
    }

    /// <summary>What an item's page never gives, the table doesn't either, and Copy says why; a certificate's text leaves as a run gets it.</summary>
    [Theory]
    [InlineData(FieldType.PrivateKey, "SPECIAL is a private key, which keypaste never releases as stored, so it was not copied.")]
    [InlineData(FieldType.Passkey, "SPECIAL is a passkey, which keypaste never releases as stored, so it was not copied.")]
    [InlineData(FieldType.File, "SPECIAL is a file, which keypaste serves only to a run, or gives an agent that asks for it, so it was not copied.")]
    [InlineData(FieldType.Certificate, null)]
    public async Task A_type_that_never_leaves_is_neither_shown_nor_copied(FieldType type, string? said)
    {
        const string stored = "made-up-stored";
        using var on = new TableFixture(seed: vault =>
        {
            var item = new EntryName(EnvConvention.GroupPath("shopfront"), "SPECIAL");

            if (type != FieldType.File)
            {
                vault.CreateVariableItem(item, "env:shopfront", new FieldWrite("SPECIAL", stored, Type: type));
                return;
            }

            vault.CreateVariableItem(item, "env:shopfront");
            using var content = new MemoryStream([1, 2, 3]);
            Assert.True(vault.AddAttachment(item, "SPECIAL", content, out _));
        });
        var cell = on.Cell("SPECIAL", "dev");

        Assert.Equal(said is null, cell.Gives);
        Assert.Equal(said is null ? stored : null, cell.Reveal());
        await on.Table.CopyAsync(cell);

        Assert.Equal(said, on.Problem);
        await Eventually.HoldsAsync(() => said is not null || on.Clipboard.Content == stored, TimeSpan.FromSeconds(5), "it was not copied");
        Assert.Equal(said is null ? stored : null, on.Clipboard.Content);
    }

    /// <summary>Beside the table, a setup key stays dots where other secrets show: in the changes waiting for Save and among a cell's earlier values.</summary>
    [Fact]
    public async Task A_setup_key_stays_hidden_in_the_changes_and_the_earlier_values()
    {
        const string replaced = "KRSXG5CTMVRXEZLU";
        using var on = new TableFixture(seed: vault =>
            vault.CreateVariableItem(new EntryName(EnvConvention.GroupPath("shopfront"), "LOGIN_CODE"), "env:shopfront", new FieldWrite("LOGIN_CODE", _setupKey, Type: FieldType.OneTimeCode)));
        on.Table.Type("LOGIN_CODE", "dev", replaced);
        on.Table.Type("SESSION_SECRET", "dev", "made-up-shown");
        on.Table.ShowsChanges = true;
        on.Table.RevealChangesCommand.Execute(null);

        var lines = on.Table.Changes.ToDictionary(change => change.Name, change => change.Lines.Single(), StringComparer.Ordinal);
        Assert.Equal((true, true), (lines["LOGIN_CODE"].Before.IsMasked, lines["LOGIN_CODE"].After.IsMasked));
        Assert.Equal("made-up-shown", lines["SESSION_SECRET"].After.Text);

        Assert.True(await on.Table.SaveAllAsync());
        Assert.Equal(replaced, on.Saved("LOGIN_CODE", "dev"));
        var cell = on.Cell("LOGIN_CODE", "dev");
        using var spec = Core.Totp.TotpSpec.FromField(replaced, "LOGIN_CODE", out _);
        Assert.Equal(spec!.Code(on.Session.Clock).Value, cell.Reveal());

        using var earlier = new ValueChoicesViewModel(on.Table, "Earlier values", cell, on.Table.EarlierChoices(cell), () => { }) { Reveals = true };
        Assert.True(Assert.Single(earlier.Rows).Value.IsMasked);
        using var others = new ValueChoicesViewModel(on.Table, "Earlier values", on.Cell("SESSION_SECRET", "dev"), on.Table.EarlierChoices(on.Cell("SESSION_SECRET", "dev")), () => { }) { Reveals = true };
        Assert.False(others.Rows[0].Value.IsMasked);
    }
}
