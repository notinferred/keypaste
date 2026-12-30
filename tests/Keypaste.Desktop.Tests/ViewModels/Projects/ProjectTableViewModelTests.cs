using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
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

    /// <summary>A lock lets a write under way finish, so an Undo that has begun takes the whole save back.</summary>
    [Fact]
    public async Task Undo_finishes_when_the_vault_locks_as_it_writes()
    {
        Table.Type("SESSION_SECRET", "prod", "made-up-session-new");
        Assert.True(await Table.SaveAllAsync());
        _on.Session.Unlocked!.AfterSerializing = bytes =>
        {
            Task.Run(() => _on.Session.Lock(VaultLockReason.Idle)).Wait(TimeSpan.FromSeconds(30));
            return bytes;
        };

        _on.Said[^1].Action!.Run();
        await Eventually.HoldsAsync(() => !_on.Session.IsUnlocked, TimeSpan.FromSeconds(30), "it never locked");
        await _on.Session.LockFinished;

        Assert.Equal("made-up-session-shared", _on.Saved("SESSION_SECRET", "prod"));
    }

    [Fact]
    public async Task A_vault_that_locked_as_it_saved_offers_no_Undo()
    {
        using var change = new HeldChange(new ProjectTableChange(ProjectTableChangeKind.RemoveKey, "NODE_ENV"));
        var (_, undo) = await Table.WriteAsync([change], Resources.Strings.RedoSave);
        Assert.NotNull(undo);
        _on.Session.Lock(VaultLockReason.Idle);

        Assert.Null(Table.Undoing(undo));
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

    /// <summary>An environment is saved as it is made, beside what is unsaved, and its Undo takes out only it, only while nothing is in it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_environment_is_saved_at_once_and_Undo_takes_it_out_while_it_is_empty(bool isFilled)
    {
        Table.Type("SESSION_SECRET", "dev", "made-up-unsaved");
        Assert.NotNull(await Table.CreateAsync("staging"));
        Assert.NotNull(await Table.CreateAsync("not a name"));
        Assert.Null(await Table.CreateAsync("preview"));

        Assert.Equal(("preview", 1), (Table.InView, Table.ChangeCount));
        Assert.Equal("made-up-session-dev", _on.Saved("SESSION_SECRET", "dev"));
        Assert.Equal("Created preview", _on.Said[^1].Words);
        using (var again = new EnvProjectViewModel(_on.Session, _on.Project.Clipboard, ProjectTableSample.Shopfront, _ => { }))
        {
            Assert.Equal(["dev", "preview", "staging", "prod"], again.Table.Environments);
        }

        var undo = _on.Said[^1].Action!;

        if (isFilled)
        {
            Table.Type("NODE_ENV", "preview", "made-up");
            Assert.True(await Table.SaveAllAsync());
        }

        undo.Run();
        await Eventually.HoldsAsync(() => isFilled ? _on.Warned.Count > 0 : !Table.Environments.Contains("preview"), TimeSpan.FromSeconds(10), "Undo did nothing");
        Assert.Equal(isFilled, Table.Environments.Contains("preview"));
        Assert.Equal(!isFilled, Table.IsAll);
        Assert.Equal(isFilled ? 0 : 1, Table.ChangeCount);
    }

    /// <summary>The window builds its screens again when its own vault locks, and a project of another vault goes on as it was.</summary>
    [Fact]
    public async Task What_is_unsaved_goes_on_in_the_projects_next_screen()
    {
        FakeClipboard windows = new();
        using ClipboardCountdown clipboard = new(windows, new ManualClock(AppClock.Start));
        Assert.Null(await Table.CreateAsync("preview"));
        Table.Type("SESSION_SECRET", "preview", "made-up-preview");
        Table.AddKey("NEW_KEY");
        var typing = Table.NewKey!.For("preview");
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
        Assert.Null(await Table.CreateAsync("later"));
        next.Reload();
        Table.NewKey!.Tick("later", true);
        await Table.NewKey.Value.PasteAt(0);
        Assert.Equal((0, 3), (_on.Clipboard.ReadCount, windows.ReadCount));
        Assert.True(await next.Table.SaveAllAsync());
        Assert.NotNull(_on.Saved("SESSION_SECRET", "preview"));
        Assert.NotNull(_on.Saved("NEW_KEY", "preview"));
        Assert.Equal((1, 2), (_on.Said.Count, said.Count));

        next.Table.Type("SESSION_SECRET", "dev", "made-up-later");
        var later = _on.Cell("SESSION_SECRET", "dev").Draft!.Value!;
        next.Dispose();
        Assert.True(later.IsZeroed);
    }

    private static HeldChange PutBack(ClipboardCountdown clipboard) =>
        HeldChange.Writing(new ProjectTableChange(ProjectTableChangeKind.SetValue, "SESSION_SECRET", "prod"), "made-up-put-back", clipboard);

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

    /// <summary>Undo leaves every item as it was before the save: the same item, in the same place, with the same tags, fields, values and types, and nothing made on the way.</summary>
    [Theory]
    [InlineData("a login loses one of two keys")]
    [InlineData("a login loses both keys")]
    [InlineData("a login loses one key and another login gives the other")]
    [InlineData("a login's own value is typed over")]
    [InlineData("two items gave the key")]
    [InlineData("an item in two environments leaves one")]
    [InlineData("an item in two environments loses its key")]
    [InlineData("a one-time code goes to the Trash")]
    [InlineData("a one-time code is deleted for good")]
    [InlineData("a one-time code leaves an item that stays")]
    [InlineData("an item too large for its history")]
    [InlineData("the first key of an environment")]
    public async Task Undo_puts_back_exactly_what_the_save_changed(string save)
    {
        using var on = new TableFixture(seed: vault =>
        {
            TagResend(vault, save.StartsWith("two items", StringComparison.Ordinal) ? "SESSION_SECRET" : "MAIL_KEY");
            vault.CreateVariableItem(_code, _prodTag, new FieldWrite("LOGIN_CODE", _setupKey, Type: FieldType.OneTimeCode));
            vault.SetRecyclesDeletedEntries(!save.EndsWith("for good", StringComparison.Ordinal));

            if (save.EndsWith("stays", StringComparison.Ordinal) || save.EndsWith("history", StringComparison.Ordinal))
            {
                Assert.True(vault.SetFields(_code, [new FieldWrite("LOGIN_REGION", "made-up-region")]));
            }

            if (save.EndsWith("history", StringComparison.Ordinal))
            {
                TooLargeForHistory.Make(vault, _code);
            }

            if (save.StartsWith("an item in two", StringComparison.Ordinal))
            {
                Assert.True(vault.AddTag(_code, "env:shopfront"));
            }
        });
        var before = Items(on);

        switch (save)
        {
            case "a login loses one key and another login gives the other":
                on.Table.RemoveKey(on.Table.Find("MAIL_KEY")!);
                UseStripe(on, "MAIL_REGION");
                break;
            case "a login loses both keys":
                on.Table.RemoveKey(on.Table.Find("MAIL_KEY")!);
                on.Table.RemoveKey(on.Table.Find("MAIL_REGION")!);
                break;
            case "a login's own value is typed over":
                on.Table.Type("MAIL_KEY", "prod", "made-up-typed");
                break;
            case "two items gave the key":
                on.Table.RemoveKey(on.Table.Find("SESSION_SECRET")!);
                break;
            case "an item in two environments leaves one":
                on.Table.Type("LOGIN_CODE", "prod", "made-up-own");
                break;
            case "the first key of an environment":
                Assert.Null(await on.Table.CreateAsync("preview"));
                before = Items(on);
                on.Table.Type("SESSION_SECRET", "preview", "made-up-preview");
                break;
            case "a login loses one of two keys":
                on.Table.RemoveKey(on.Table.Find("MAIL_KEY")!);
                break;
            default:
                on.Table.RemoveKey(on.Table.Find("LOGIN_CODE")!);
                break;
        }

        Assert.True(await on.Table.SaveAllAsync());
        Assert.NotEqual(before, Items(on));

        on.Said[^1].Action!.Run();
        await on.Session.WritingAsync(() => true);

        Assert.Equal(before, Items(on));
        Assert.Empty(on.Warned);
        Assert.Null(on.Problem);
    }

    /// <summary>Undo changes nothing once an item its save touched, or what gives its keys, is no longer as the save left it, and says which, though the project was left.</summary>
    [Theory]
    [InlineData("another item holds what it took out", "LOGIN_CODE")]
    [InlineData("the item moved to another environment", "LOGIN_CODE")]
    [InlineData("the item was brought back, changed and deleted again", "LOGIN_CODE")]
    [InlineData("the item was deleted for good", "LOGIN_CODE")]
    [InlineData("the key was given another value", "LOGIN_CODE")]
    [InlineData("the key was marked again", "NODE_ENV")]
    [InlineData("the login was changed", "Resend")]
    [InlineData("a field of the login was given another type here", "Resend")]
    [InlineData("another item gives the login's other key", "MAIL_REGION")]
    [InlineData("the environment was renamed", "the project")]
    public async Task Undo_changes_nothing_once_what_the_save_left_was_changed(string since, string changed)
    {
        var isLogin = since.Contains("login", StringComparison.Ordinal);
        var stays = since is "another item holds what it took out" or "the item moved to another environment";
        using var on = new TableFixture(seed: vault =>
        {
            TagResend(vault);
            vault.SetFields(ProjectTableSample.Resend, [new FieldWrite("Home region", "made-up", Protect: false, Type: FieldType.Text)]);
            vault.CreateVariableItem(_code, _prodTag, new FieldWrite("LOGIN_CODE", _setupKey, Type: FieldType.OneTimeCode));

            if (stays)
            {
                Assert.True(vault.SetFields(_code, [new FieldWrite("LOGIN_REGION", "made-up-region")]));
            }

            if (since == "another item holds what it took out")
            {
                Assert.True(vault.AddTag(_code, "env:shopfront"));
            }
        });

        if (since == "another item holds what it took out")
        {
            on.Table.Type("LOGIN_CODE", "prod", "made-up-ordinary");
        }
        else
        {
            on.Table.RemoveKey(on.Table.Find(isLogin ? "MAIL_KEY" : since == "the environment was renamed" ? "LOGIN_CODE" : changed)!);
        }

        Assert.True(await on.Table.SaveAllAsync());
        var undo = on.Said[^1].Action!;
        var bin = on.Session.Read(vault => vault.ReadRecycled().Where(entry => entry.Title == "LOGIN_CODE").Select(entry => entry.Id).ToList(), []);

        if (since == "a field of the login was given another type here")
        {
            Assert.Null(await on.Session.WritingAsync(() => on.Session.ConfirmTypes(ProjectTableSample.Resend, [("Home region", FieldType.Secret)])));
        }

        Assert.True((await on.Session.WriteAsync(
            vault =>
            {
                switch (since)
                {
                    case "a field of the login was given another type here":
                        return true;
                    case "another item gives the login's other key":
                        vault.CreateVariableItem(new EntryName(EnvConvention.GroupPath("shopfront"), "made-up-other"), _prodTag, new FieldWrite("MAIL_REGION", "made-up-later"));
                        return true;
                    case "the environment was renamed":
                        return StageRename.Preview(vault, "shopfront", "prod", "qa").TryApply(vault, out _);
                    case "another item holds what it took out":
                        return vault.RemoveField(_code, "LOGIN_CODE");
                    case "the item moved to another environment":
                        return vault.RemoveTags(_code, [_prodTag]) && vault.AddTag(_code, "env:shopfront");
                    case "the item was brought back, changed and deleted again":
                        vault.RestoreRecycled(bin.Single());
                        vault.SetFields(_code, [new FieldWrite("LOGIN_CODE", "KRSXG5CTMVRXEZLU")]);
                        return vault.RemoveEntry(_code) == DeletionOutcome.Recycled;
                    case "the item was deleted for good":
                        return vault.PurgeRecycled(bin.Single());
                    case "the key was marked again":
                        ProjectTableEdit.Apply(vault, "shopfront", [new ProjectTableChange(ProjectTableChangeKind.SetValue, "NODE_ENV", "dev", "made-up"), new ProjectTableChange(ProjectTableChangeKind.MarkNotSecret, "NODE_ENV")]);
                        return true;
                    case "the login was changed":
                        return vault.SetFields(ProjectTableSample.Resend, [new FieldWrite("MAIL_REGION", "made-up-later")]);
                    default:
                        ProjectTableEdit.Apply(vault, "shopfront", [new ProjectTableChange(ProjectTableChangeKind.SetValue, "LOGIN_CODE", "prod", "made-up-later")]);
                        return true;
                }
            },
            done => done)).Value);
        var before = Items(on);
        on.Project.Dispose();

        undo.Run();
        await on.Session.WritingAsync(() => true);
        await Eventually.HoldsAsync(() => on.Warned.Count > 0 || Items(on) != before, TimeSpan.FromSeconds(10), "Undo said nothing");

        Assert.Equal(before, Items(on));
        Assert.Equal($"This can't be undone: {changed} was changed after that save.", Assert.Single(on.Warned).Words);
    }

    /// <summary>What Undo needs holds the values as they were, so nothing keeps it once the vault locks, its notice goes or it has run, the last write the session remembers included.</summary>
    [Theory]
    [InlineData("the vault locks")]
    [InlineData("the notice goes")]
    [InlineData("Undo has run")]
    public async Task What_Undo_holds_is_let_go(string ends)
    {
        var (held, offer) = await Save();
        Assert.True(held.IsAlive);

        switch (ends)
        {
            case "the vault locks":
                _on.Session.Lock(VaultLockReason.Idle);
                await _on.Session.LockFinished;
                break;
            case "the notice goes":
                offer.Gone?.Invoke();
                break;
            default:
                offer.Run();
                await Eventually.HoldsAsync(() => _on.Saved("SESSION_SECRET", "prod") == "made-up-session-shared", TimeSpan.FromSeconds(10), "it was not taken back");
                break;
        }

        await Eventually.HoldsAsync(() => { GC.Collect(); GC.WaitForPendingFinalizers(); return !held.IsAlive; }, TimeSpan.FromSeconds(5), "something still holds it");
        GC.KeepAlive(offer);

        async Task<(WeakReference Held, ToastAction Offer)> Save()
        {
            using var change = HeldChange.Writing(new ProjectTableChange(ProjectTableChangeKind.SetValue, "SESSION_SECRET", "prod"), "made-up-session-new", _on.Project.Clipboard);
            var (_, undo) = await Table.WriteAsync([change], Resources.Strings.RedoSave);
            return (new WeakReference(undo), Table.Undoing(undo)!);
        }
    }

    /// <summary>A key hidden again and brought back by Undo is given to agents here as it was, with nothing left to confirm.</summary>
    [Fact]
    public async Task Undoing_Make_secret_gives_agents_here_the_key_again()
    {
        await Table.SetNotSecretAsync(Table.Find("SENTRY_AUTH_TOKEN")!, notSecret: true);
        await Table.SetNotSecretAsync(Table.Find("SENTRY_AUTH_TOKEN")!, notSecret: false);

        await _on.UndoAsync(() => Table.Find("SENTRY_AUTH_TOKEN") is { IsNotSecret: true });

        Assert.False(Table.WaitsForAgentsHere(Table.Find("SENTRY_AUTH_TOKEN")!));
        Assert.Null(_on.Problem);
    }

    private static readonly EntryName _code = new(EnvConvention.GroupPath("shopfront"), "LOGIN_CODE");

    // Every item outside the Trash whole, but for its times and history.
    private static string Items(TableFixture on)
    {
        using var read = on.Session.Read();
        var vault = read.Vault!;
        return string.Join('\n', vault.ReadTags()
            .Select(item => $"{vault.EntryUuid(item.Name)} {item.Name} [{string.Join(' ', item.Tags.Order(StringComparer.Ordinal))}] {string.Join(' ', vault.Fields(item.Name)!.Select(field => $"{field.Name}={vault.ReadField(item.Name, field.Name)} {field.Type} {field.IsProtected}"))} {vault.Find(item.Name)?.Password}")
            .Order(StringComparer.Ordinal));
    }

    private static void UseStripe(TableFixture on, string key) =>
        new LoginPickerViewModel(on.Table, on.Cell(key, "prod"), [on.Cell(key, "prod")], () => { }).Logins.Single(login => login.Title == "Stripe")
            .Fields.Single(field => field.Name == "Secret key").Use.Execute(null);

    private const string _prodTag = "env:shopfront:prod";

    private static void TagResend(Vault vault, string key = "MAIL_KEY")
    {
        vault.SetFields(ProjectTableSample.Resend, [new FieldWrite(key, "made-up-mail"), new FieldWrite("MAIL_REGION", "made-up-region")]);
        Assert.True(vault.AddTag(ProjectTableSample.Resend, _prodTag));
    }

    [Fact]
    public async Task A_field_of_a_login_fills_a_missing_cell_and_stays_the_logins()
    {
        var picker = new LoginPickerViewModel(Table, _on.Cell("STRIPE_SECRET_KEY", "prod"), [_on.Cell("STRIPE_SECRET_KEY", "prod")], () => { });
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
        Assert.Equal(TableFilter.None, Table.Filter);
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
    public void One_environment_is_in_view_or_every_one_and_one_that_is_gone_leaves_them_all()
    {
        Assert.True(Table.IsAll);
        Table.Open("prod");
        Assert.Equal(["prod"], Table.Shown);
        Assert.Equal((1, 1, 0), (Table.MissingCount, Table.MissingIn("staging"), Table.MissingIn("dev")));

        Table.Open(null);
        Assert.Equal(["dev", "staging", "prod"], Table.Shown);

        Table.Open("no-such");
        Assert.True(Table.IsAll);
    }

    [Fact]
    public async Task A_project_opens_where_it_was_last_and_follows_a_renamed_environment()
    {
        Table.Open("staging");
        Assert.Equal("staging", Reopened());
        Assert.DoesNotContain("staging", File.ReadAllText(Path.Combine(_on.Home, "projects-in-view.txt")), StringComparison.Ordinal);

        await _on.Project.RenameEnvironmentAsync("staging", "preview");
        Assert.Equal("preview", Reopened());

        Table.Open(null);
        Assert.Null(Reopened());

        string? Reopened()
        {
            using var again = new EnvProjectViewModel(_on.Session, _on.Project.Clipboard, ProjectTableSample.Shopfront, _ => { });
            return again.Table.InView;
        }
    }

    /// <summary>One value goes to each ticked environment and is each one's own from then on; the one in view starts ticked, and with every one in view the first that isn't protected.</summary>
    [Fact]
    public async Task A_new_key_gives_its_value_to_the_ticked_environments_and_leaves_the_rest_missing()
    {
        Table.Open("prod");
        Table.AddKey("ALGOLIA_APP_ID");
        Assert.Equal(["prod"], Table.Environments.Where(Table.NewKey!.GoesTo));
        Table.CancelNewKey();
        Table.Open(null);
        Table.AddKey("ALGOLIA_APP_ID");
        var adding = Table.NewKey!;
        Assert.Equal(["dev"], Table.Environments.Where(adding.GoesTo));
        adding.Tick("staging", true);
        adding.Value.TypeOver("made-up-same");
        Assert.True(Table.FinishNewKey());

        Assert.Equal((1, "ALGOLIA_APP_ID", "ALGOLIA_APP_ID"), (Table.ChangeCount, Table.Rows[0].Name, Table.OpenedKey));
        Assert.True(await Table.SaveAllAsync());
        Assert.Equal(["made-up-same", "made-up-same", null], Table.Environments.Select(environment => _on.Saved("ALGOLIA_APP_ID", environment)));

        Assert.True(await _on.Project.SaveAsync("staging", "ALGOLIA_APP_ID", "made-up-own"));
        Assert.Equal("made-up-same", _on.Saved("ALGOLIA_APP_ID", "dev"));
    }

    [Fact]
    public void A_new_keys_value_with_no_environment_ticked_goes_nowhere_and_says_so()
    {
        Table.AddKey("ALGOLIA_APP_ID");
        var adding = Table.NewKey!;
        adding.Tick("dev", false);
        Assert.True(adding.CanAdd);
        adding.Value.TypeOver("made-up");
        Assert.False(adding.CanAdd);
        Assert.False(Table.FinishNewKey());
        Assert.NotNull(adding.Problem);
    }

    [Theory]
    [InlineData("session_secret", "SESSION_SECRET is already here")]
    [InlineData("NOT A NAME", null)]
    [InlineData("", null)]
    public void A_name_that_is_taken_or_no_program_can_read_says_so_and_adds_nothing(string name, string? words)
    {
        Table.AddKey(name);
        Table.NewKey!.For("dev").TypeOver("x");

        Assert.False(Table.FinishNewKey());

        Assert.NotNull(Table.NewKey!.Problem);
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
        var made = _on.Project.Generators.Shown!.Reveal();
        Assert.Equal("made-up-session-dev", cell.Read());
        Assert.False(Table.HasChanges);

        await _on.Project.Generators.Shown.UseCommand.ExecuteAsync(null);
        Assert.Null(_on.Project.Generators.Shown);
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
        _on.Project.Generators.Shown!.CancelCommand.Execute(null);

        Assert.Null(_on.Project.Generators.Shown);
        Assert.False(Table.HasChanges);
    }

    [Fact]
    public async Task Generating_a_logins_value_starts_from_its_settings_and_changes_every_place_that_uses_it()
    {
        Assert.Equal(WriteOutcome.Saved, _on.Session.Write(vault => vault.RememberGeneratorSettings(ProjectTableSample.Resend, SecretRecipe.For(PasswordRecipe.Default with { Length = 41 })), _ => true).Outcome);

        Table.Generate(_on.Cell("RESEND_API_KEY", "dev"));
        var made = _on.Project.Generators.Shown!.Reveal();
        Assert.Equal(41, made!.Length);
        await _on.Project.Generators.Shown.UseCommand.ExecuteAsync(null);

        Assert.Equal(made, _on.Cell("RESEND_API_KEY", "dev").Read());
        Assert.Equal(made, _on.Cell("RESEND_API_KEY", "staging").Read());
        Assert.False(_on.Cell("RESEND_API_KEY", "prod").IsChanged);
    }

    [Fact]
    public async Task Generate_fills_a_new_keys_value()
    {
        Table.AddKey("NEW_SECRET");
        Table.GenerateForNewKey();
        var made = _on.Project.Generators.Shown!.Reveal();
        await _on.Project.Generators.Shown.UseCommand.ExecuteAsync(null);

        Assert.Equal(made, Table.NewKey!.Value.Compose());
    }

    /// <summary>The place is checked again at Apply: one that a change from elsewhere gave another login, or took away, is filled with nothing.</summary>
    [Theory]
    [InlineData("another login")]
    [InlineData("removed")]
    [InlineData("used in one more place")]
    [InlineData("another value")]
    public async Task Apply_fills_nothing_once_the_place_changed(string change)
    {
        Table.Generate(_on.Cell("RESEND_API_KEY", "dev"));
        var opened = _on.Project.Generators.Shown!;
        var made = opened.Reveal();
        Assert.Equal(WriteOutcome.Saved, _on.Session.Write(
            vault =>
            {
                if (change == "another value")
                {
                    return vault.EditItem(ProjectTableSample.Resend, new ItemEdit { Fields = [new FieldEdit("API key", "API key", "changed-elsewhere")] }).Outcome == ItemEditOutcome.Edited;
                }

                ProjectTableSample.Apply(vault, "shopfront", [change switch
                {
                    "another login" => ProjectTableSample.From("RESEND_API_KEY", "dev", ProjectTableSample.Stripe, "password"),
                    "removed" => new ProjectTableChange(ProjectTableChangeKind.RemoveKey, "RESEND_API_KEY"),
                    _ => ProjectTableSample.From("RESEND_API_KEY", "prod", ProjectTableSample.Resend, "API key"),
                }]);
                return true;
            },
            _ => true).Outcome);
        _on.Project.Reload();

        await opened.UseCommand.ExecuteAsync(null);

        Assert.False(_on.Table.HasChanges);
        Assert.Same(opened, _on.Project.Generators.Shown);
        Assert.Equal(made, opened.Reveal());
        Assert.False(opened.Uses);
        Assert.Equal("RESEND_API_KEY changed, so nothing was filled.", opened.Said);
    }

    /// <summary>The window names every place Apply changes, not only the one it was opened at.</summary>
    [Fact]
    public void The_generator_names_every_place_it_changes()
    {
        Table.Generate(_on.Cell("RESEND_API_KEY", "dev"));
        var detail = _on.Project.Generators.Shown!.Place!.Detail;
        Assert.Contains("dev", detail, StringComparison.Ordinal);
        Assert.Contains("Resend", detail, StringComparison.Ordinal);
        Assert.Contains("staging", detail, StringComparison.Ordinal);

        Table.Generate(_on.Cell("SESSION_SECRET", "dev"));
        Assert.EndsWith("› dev", _on.Project.Generators.Shown!.Place!.Detail, StringComparison.Ordinal);

        Table.AddKey("NEW_SECRET");
        Assert.True(Table.NewKey!.GoesTo("dev"));
        Table.NewKey.Tick("staging", true);
        Table.GenerateForNewKey();
        Assert.EndsWith("› dev, staging", _on.Project.Generators.Shown!.Place!.Detail, StringComparison.Ordinal);
    }

    /// <summary>A new key's value is filled only while it goes to the environments the window named.</summary>
    [Fact]
    public async Task Apply_fills_no_new_key_once_its_environments_changed()
    {
        Table.AddKey("NEW_SECRET");
        Table.GenerateForNewKey();
        var opened = _on.Project.Generators.Shown!;
        Table.NewKey!.Tick("prod", true);

        await opened.UseCommand.ExecuteAsync(null);

        Assert.False(Table.NewKey.Value.HasValue || opened.Uses);
        Assert.Equal("NEW_SECRET changed, so nothing was filled.", opened.Said);
    }

    [Fact]
    public void Locking_closes_the_generator()
    {
        Table.Generate(_on.Cell("SESSION_SECRET", "dev"));
        _on.Session.Lock(VaultLockReason.Manual);
        _on.Project.Reload();

        Assert.Null(_on.Project.Generators.Shown);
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

        Assert.NotNull(Table.SaveProblem);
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
