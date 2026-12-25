using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// A change whose save fails leaves nothing behind in the open vault: it can be made again once the cause is gone, and a
/// later save writes it only then. What counts is the vault file, opened again.
/// </summary>
[Trait("Level", "Integration")]
public sealed class FailedSaveTests : IDisposable
{
    private static readonly EntryName _example = new(string.Empty, "example");

    private readonly TempVault _fixture = new();
    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _countdown = new(new FakeClipboard(), new ManualClock(AppClock.Start));
    private readonly List<string> _toasts = [];
    private readonly EntriesViewModel _entries;

    public FailedSaveTests()
    {
        // The system's clock, since a refused save sleeps between its attempts.
        _session = new AppVaultSession(CheapKeyDerivation.Policy, TimeProvider.System, home: _fixture.Home);
        Unlock();
        _entries = new EntriesViewModel(_session, _countdown) { Toast = (said, _) => _toasts.Add(said) };
    }

    private string Backups => VaultBackups.DirectoryFor(_fixture.Path_);

    public void Dispose()
    {
        _entries.Dispose();
        _countdown.Dispose();
        _session.Dispose();
        _fixture.Dispose();
    }

    [Theory]
    [InlineData("no room for the copy kept first")]
    [InlineData("the folder can't be written")]
    [InlineData("the folder is gone")]
    public void A_new_item_whose_save_failed_is_saved_once_by_a_second_Save(string cause)
    {
        if (cause != "no room for the copy kept first")
        {
            Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "This account can write to the folder, or can't move it while its vault is open.");
        }

        var form = Filled("gitlab");
        var restore = Break(cause);

        _entries.ConfirmAddCommand.Press();

        Assert.Same(form, _entries.NewItem);
        Assert.Single(_toasts);
        Assert.Null(form.TitleProblem);
        Assert.Equal("this new item", form.UnsavedDraft);
        Assert.Equal(("gitlab", "me", "typed notes"), (form.Title, form.Username, form.Notes));

        // Pressing Save while nothing has changed says so again, and still makes nothing.
        _entries.ConfirmAddCommand.Press();
        Assert.Equal(2, _toasts.Count);
        Assert.Null(form.TitleProblem);

        restore();
        _entries.ConfirmAddCommand.Press();

        Assert.False(_entries.IsAdding);
        var made = Assert.Single(OnDisk(), entry => entry.Title != "example");
        Assert.Equal(("gitlab", "me", "typed-password", "typed notes"), (made.Title, made.Username, made.Password, made.Notes));
    }

    /// <summary>A vault's file someone moved away is no failure: the save writes the whole vault to its place again, the new item once.</summary>
    [Fact]
    public void A_new_item_saved_while_the_file_is_gone_is_in_the_file_written_in_its_place()
    {
        Filled("gitlab");
        File.Delete(_fixture.Path_);

        _entries.ConfirmAddCommand.Press();

        Assert.False(_entries.IsAdding);
        Assert.Equal(["example", "gitlab"], OnDisk().Select(entry => entry.Title).Order(StringComparer.Ordinal));
    }

    /// <summary>A star whose save fails is put back, and the sidebar lists Favorites only while it did before.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_star_that_could_not_be_saved_leaves_the_star_and_the_sidebar_as_they_were(bool starred)
    {
        if (starred)
        {
            Assert.Equal(WriteOutcome.Saved, _session.Write(vault => vault.AddTag(_example, Favorites.Tag), added => added).Outcome);
            _session.Lock(VaultLockReason.Manual);
            Unlock();
            Directory.Delete(Backups, recursive: true);
        }

        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clipboard: new FakeClipboard());
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = Assert.Single(entries.Rows);
        Assert.Equal(starred, ListsFavorites());
        Break();

        await entries.Detail!.ToggleFavoriteCommand.ExecuteAsync(null);

        Assert.NotNull(entries.Error);
        Assert.Equal(starred, entries.Detail.IsFavorite);
        Assert.Equal(starred, ListsFavorites());

        bool ListsFavorites() => shell.SidebarRows.Any(row => row is PlaceRow { Place: ItemPlace.Favorites });
    }

    [Fact]
    public void A_new_items_changed_title_after_a_failed_save_makes_one_item()
    {
        var form = Filled("gitlab");
        var restore = Break();
        _entries.ConfirmAddCommand.Press();
        restore();

        form.Title = "gitlab work";
        _entries.ConfirmAddCommand.Press();

        Assert.Equal(["example", "gitlab work"], OnDisk().Select(entry => entry.Title).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Cancel_after_a_failed_save_discards_the_new_item_from_every_later_save()
    {
        Filled("gitlab");
        var restore = Break();
        _entries.ConfirmAddCommand.Press();
        restore();

        _entries.CancelAddCommand.Press();
        ChangeSomethingElse();

        Assert.False(_entries.IsAdding);
        Assert.Equal("example", Assert.Single(OnDisk()).Title);
        Assert.Empty(_session.Read(vault => vault.ReadGeneratorHistory(), []));
        Assert.False(_session.HasUnsaved);
    }

    /// <summary>A save that began before a lock belongs to that unlock: the session opened again, even on another file, never receives the item.</summary>
    [Fact]
    public async Task A_new_item_whose_vault_locked_before_its_turn_is_never_written_to_the_next_one_opened()
    {
        using var other = new TempVault();
        using var release = new ManualResetEventSlim();
        Filled("gitlab");
        var holding = _session.WritingAsync(() => release.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));

        var saving = _entries.ConfirmAddCommand.ExecuteAsync(null);
        _session.Lock(VaultLockReason.Manual);
        Unlock(other.Path_);
        release.Set();
        await holding;
        await saving;

        Assert.Equal("example", Assert.Single(OnDisk(other.Path_)).Title);
        Assert.Equal("example", Assert.Single(OnDisk()).Title);
    }

    /// <summary>A form left while it saves can no longer say a title is taken under its title, so the notice does.</summary>
    [Fact]
    public async Task A_title_taken_while_a_form_that_closed_was_saving_is_still_said()
    {
        using var release = new ManualResetEventSlim();
        Filled("gitlab");
        var holding = _session.WritingAsync(() =>
        {
            release.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            return _session.Write(vault => { vault.AddEntry(new VaultEntry { Title = "gitlab", Password = "first" }); return true; }, added => added);
        });

        var saving = _entries.ConfirmAddCommand.ExecuteAsync(null);
        _entries.Selected = _entries.Rows.Single(row => row.Title == "example");
        Assert.False(_entries.IsAdding);
        release.Set();
        await holding;
        await saving;

        Assert.Contains("gitlab", Assert.Single(_toasts), StringComparison.Ordinal);
        Assert.Equal("first", Assert.Single(OnDisk(), entry => entry.Title == "gitlab").Password);
    }

    /// <summary>An item's own changes behave as a new item does: nothing of a failed one is in the file a later save writes, and made again it is there once.</summary>
    [Theory]
    [InlineData("edit")]
    [InlineData("favorite")]
    [InlineData("attachment")]
    [InlineData("duplicate")]
    [InlineData("delete")]
    [InlineData("leave out of checks")]
    public async Task An_items_change_whose_save_failed_is_in_no_later_save_and_can_be_made_again(string change)
    {
        var file = Path.Combine(_fixture.Home, "license.txt");
        await File.WriteAllTextAsync(file, "attached", TestContext.Current.CancellationToken);
        using var entries = new EntriesViewModel(_session, _countdown, picker: new FakeVaultFilePicker { AttachmentPath = file });
        entries.Selected = entries.Rows.Single();
        var before = Shape();
        var restore = Break();

        await MakeAsync(entries, change);
        Assert.Equal(before, Shape());
        Assert.Equal(before, OpenShape());

        restore();
        Assert.Equal(WriteOutcome.Saved, _session.Write(vault => { vault.AddEntry(new VaultEntry { Title = "other", GroupPath = "elsewhere" }); return true; }, added => added).Outcome);
        Assert.Equal(before, Shape());

        await MakeAsync(entries, change);
        var made = Shape();
        Assert.NotEqual(before, made);
        Assert.Equal(made, OpenShape());

        async Task MakeAsync(EntriesViewModel screen, string what)
        {
            var detail = screen.Detail!;

            switch (what)
            {
                case "edit":
                    if (!detail.IsEditing)
                    {
                        detail.EditCommand.Press();
                    }

                    detail.DraftUsername = "changed";
                    await detail.SaveCommand.ExecuteAsync(null);
                    break;
                case "favorite":
                    await detail.ToggleFavoriteCommand.ExecuteAsync(null);
                    break;
                case "attachment":
                    await detail.Attachments.AddCommand.ExecuteAsync(null);
                    break;
                case "duplicate":
                    await screen.DuplicateCommand.ExecuteAsync(null);
                    break;
                case "delete":
                    await screen.DeleteCommand.ExecuteAsync(null);
                    break;
                default:
                    await detail.ToggleChecksCommand.ExecuteAsync(null);
                    break;
            }
        }
    }

    /// <summary>A change that stops on an exception keypaste did not expect is taken back as a refused one is, and the exception reaches the caller as it was thrown.</summary>
    [Theory]
    [InlineData("the edit")]
    [InlineData("what is asked of it")]
    [InlineData("the queue's edit")]
    [InlineData("an edit of this unlock")]
    public async Task A_change_an_exception_stopped_is_in_no_later_save(string where)
    {
        var before = Shape();
        var thrown = new InvalidOperationException("stopped half way");
        bool HalfWay(Vault vault)
        {
            vault.AddEntry(new VaultEntry { Title = "half made" });
            vault.AddTag(_example, "half made");
            return where == "what is asked of it" ? true : throw thrown;
        }

        var caught = await Assert.ThrowsAsync<InvalidOperationException>(async () => _ = where switch
        {
            "what is asked of it" => _session.Write(HalfWay, _ => throw thrown),
            "the queue's edit" => await _session.WriteAsync(HalfWay, made => made),
            "an edit of this unlock" => _session.WriteFor(_session.Lifetime!, HalfWay, made => made),
            _ => _session.Write(HalfWay, made => made),
        });

        Assert.Same(thrown, caught);
        Assert.Equal(before, OpenShape());
        Assert.False(_session.HasUnsaved);
        Assert.Equal(WriteOutcome.Saved, _session.Write(vault => { vault.AddEntry(new VaultEntry { Title = "later", GroupPath = "elsewhere" }); return true; }, added => added).Outcome);
        Assert.Equal(before, Shape());
    }

    /// <summary>A form left while it saves comes back, as it was typed, when the save fails, and its Save then works.</summary>
    [Theory]
    [InlineData("new", "another item")]
    [InlineData("new", "another page")]
    [InlineData("edit", "another item")]
    [InlineData("edit", "another page")]
    public async Task A_form_left_while_it_saves_comes_back_when_the_save_fails(string kind, string leftFor)
    {
        AddOther();
        using var shell = Shell();
        var form = Fill(shell, kind);
        var restore = Break();

        await SaveAndLeaveAsync(shell, form, leftFor);

        var entries = shell.EntriesInView!;
        Assert.Same(form, entries.OpenForm);
        AssertHoldsWhatWasTyped(form);
        Assert.True(kind == "new" ? shell.Toasts.Shown.Count == 1 : entries.HasError);

        restore();
        await SaveAsync(entries);

        Assert.Null(entries.OpenForm);
        AssertWritten(kind);
    }

    /// <summary>What the person went on to type is not covered or discarded: the failure is said, and the form waits for theirs to close.</summary>
    [Theory]
    [InlineData("new")]
    [InlineData("edit")]
    public async Task A_form_whose_save_failed_waits_for_the_one_typed_since(string kind)
    {
        AddOther();
        using var shell = Shell();
        var form = Fill(shell, kind);
        var restore = Break();
        NewItemViewModel? since = null;

        await SaveAndLeaveAsync(shell, form, "another item", () => since = NewItemForm.Open(shell.EntriesInView!, "since"));

        Assert.Same(since, shell.EntriesInView!.OpenForm);
        Assert.Equal("since", since!.Title);
        Assert.Single(shell.Toasts.Shown);

        shell.EntriesInView.CancelAddCommand.Press();
        _ticks.Advance(TimeSpan.FromSeconds(1));

        Assert.Same(form, shell.EntriesInView!.OpenForm);
        AssertHoldsWhatWasTyped(form);
        restore();
        await SaveAsync(shell.EntriesInView);
        AssertWritten(kind);
    }

    /// <summary>Nothing moves under a folder's or a smart group's dialog: a menu command waits, and so does a form whose save failed, until the dialog closes.</summary>
    [Theory]
    [InlineData("folder")]
    [InlineData("smart group")]
    public async Task A_dialog_keeps_menu_commands_and_a_form_whose_save_failed_from_the_window_beneath(string dialog)
    {
        AddOther();
        using var shell = Shell();
        var agents = new AppCommands(new AppCommandHost { Session = _session, Shell = () => shell, Unlock = () => null }).All.Single(command => command.Header == "Agents");
        var form = Fill(shell, "new");
        Break();
        var ranBehind = false;

        await SaveAndLeaveAsync(shell, form, "another page", () =>
        {
            Assert.True(agents.CanRun());
            (dialog == "folder" ? shell.NewFolderCommand : (System.Windows.Input.ICommand)shell.NewSmartGroupCommand).Execute(null);
            ranBehind = agents.CanRun();
        });

        Assert.Equal((dialog == "folder", dialog != "folder"), (shell.HasFolderPrompt, shell.HasSmartGroupEditor));
        _ticks.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal((false, false), (ranBehind, ReferenceEquals(form, shell.EntriesInView?.OpenForm)));

        (dialog == "folder" ? shell.FolderPrompt!.CancelCommand : (System.Windows.Input.ICommand)shell.SmartGroupEditor!.CancelCommand).Execute(null);
        _ticks.Advance(TimeSpan.FromSeconds(1));
        Assert.Same(form, shell.EntriesInView?.OpenForm);
        AssertHoldsWhatWasTyped(form);
    }

    /// <summary>A form left while it saves closes once the save lands, and what was typed since stays on the screen.</summary>
    [Theory]
    [InlineData("new")]
    [InlineData("edit")]
    public async Task A_form_left_while_it_saves_closes_once_the_save_lands(string kind)
    {
        AddOther();
        using var shell = Shell();
        var form = Fill(shell, kind);
        NewItemViewModel? since = null;

        await SaveAndLeaveAsync(shell, form, "another item", () => since = NewItemForm.Open(shell.EntriesInView!, "since"));

        Assert.Same(since, shell.EntriesInView!.OpenForm);
        Assert.Equal("since", since!.Title);
        Assert.True(PasswordOf(form).IsZeroed);
        AssertWritten(kind);
    }

    /// <summary>With a form waiting off the screen and another typed since, the quit's question counts both.</summary>
    [Theory]
    [InlineData("new")]
    [InlineData("edit")]
    public async Task Two_forms_a_quit_would_lose_are_both_said(string kind)
    {
        AddOther();
        using var shell = Shell();
        var form = Fill(shell, kind);
        Break();
        await SaveAndLeaveAsync(shell, form, "another item", () => NewItemForm.Open(shell.EntriesInView!, "since"));

        Assert.True(shell.AsksBeforeDroppingForm(() => { }));
        Assert.Equal("Discard what you typed in 2 items?", shell.DiscardPrompt);
    }

    /// <summary>A form kept until its save answers holds nothing once its vault locks or the window closes, however the save ends.</summary>
    [Theory]
    [InlineData("new", true)]
    [InlineData("edit", true)]
    [InlineData("new", false)]
    [InlineData("edit", false)]
    public async Task A_form_left_while_it_saves_holds_nothing_after_the_lock_or_the_quit(string kind, bool locks)
    {
        AddOther();
        using var shell = Shell();
        var form = Fill(shell, kind);
        List<DroppedEdit> lost = [];
        _session.NotSavedAtLock += (_, dropped) => lost.Add(dropped);
        Break();

        await SaveAndLeaveAsync(shell, form, "another page", () =>
        {
            Assert.False(PasswordOf(form).IsZeroed);

            if (locks)
            {
                _session.Lock(VaultLockReason.Manual);
                shell.RememberDroppedEdit();
            }

            shell.Dispose();
            Assert.True(PasswordOf(form).IsZeroed);
        });

        Assert.True(PasswordOf(form).IsZeroed);
        Assert.Empty(shell.DroppedEdits);
        Assert.Equal(locks ? [_session.Identity?.Key ?? KeyOf()] : [], lost.Select(dropped => dropped.VaultKey));
    }

    private readonly ManualClock _ticks = new(AppClock.Start);

    private ShellViewModel Shell() => new(_session, _fixture.Home, authority: null, clock: _ticks);

    private string KeyOf()
    {
        Unlock();
        return _session.Identity!.Key;
    }

    // Another program's item, so this unlock has kept no copy yet and its first save can still fail to.
    private void AddOther()
    {
        _session.Lock(VaultLockReason.Manual);

        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { Title = "other" });
            vault.Save();
        }

        if (Directory.Exists(Backups))
        {
            Directory.Delete(Backups, recursive: true);
        }

        Unlock();
    }

    private static SecretField PasswordOf(IItemForm form) => form is NewItemViewModel adding ? adding.Password : ((EntryDetailViewModel)form).NewPassword;

    private static IItemForm Fill(ShellViewModel shell, string kind)
    {
        var entries = shell.EntriesInView!;

        if (kind == "new")
        {
            var form = NewItemForm.Open(entries, "gitlab");
            form.Username = "typed-user";
            form.Password.Clear();
            form.Password.Type('p');
            return form;
        }

        entries.Selected = entries.Rows.Single(row => row.Title == "example");
        var pane = entries.Detail!;
        pane.EditCommand.Press();
        pane.DraftUsername = "typed-user";
        pane.NewPassword.Clear();
        pane.NewPassword.Type('p');
        return pane;
    }

    private static void AssertHoldsWhatWasTyped(IItemForm form)
    {
        Assert.NotNull(form.UnsavedChanges);
        Assert.Equal("typed-user", form is NewItemViewModel adding ? adding.Username : ((EntryDetailViewModel)form).DraftUsername);
        Assert.Equal("p", PasswordOf(form).Compose());
    }

    private void AssertWritten(string kind)
    {
        var titles = OnDisk().Select(entry => entry.Title).Order(StringComparer.Ordinal);
        Assert.Equal(kind == "new" ? ["example", "gitlab", "other"] : ["example", "other"], titles);
        var written = OnDisk().Single(entry => entry.Title == (kind == "new" ? "gitlab" : "example"));
        Assert.Equal(("typed-user", "p"), (written.Username, written.Password));
    }

    private static Task SaveAsync(EntriesViewModel entries) =>
        entries.IsAdding ? entries.ConfirmAddCommand.ExecuteAsync(null) : entries.Detail!.SaveCommand.ExecuteAsync(null);

    // Another write holds the queue, so the save is still waiting when the form is left.
    private async Task SaveAndLeaveAsync(ShellViewModel shell, IItemForm form, string leftFor, Action? thenDo = null)
    {
        using var release = new ManualResetEventSlim();
        var holding = _session.WritingAsync(() => release.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        var saving = SaveAsync(shell.EntriesInView!);
        Assert.True(form.IsWriting);

        if (leftFor == "another item")
        {
            shell.EntriesInView!.Selected = shell.EntriesInView.Rows.Single(row => row.Title == "other");
        }
        else
        {
            shell.Current = Destinations.Of(DestinationKind.Settings);
        }

        Assert.NotSame(form, shell.EntriesInView?.OpenForm);
        thenDo?.Invoke();
        release.Set();
        await holding;
        await saving;
    }

    /// <summary>Several items deleted forever, or restored, are all back in Trash when the save fails, and the screen says why; the answer can be given again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Several_Trash_items_whose_save_failed_all_stay_in_Trash(bool erases)
    {
        string[] titles = ["a", "b", "c"];
        Assert.Equal(WriteOutcome.Saved, _session.Write(
            vault =>
            {
                foreach (var title in titles)
                {
                    vault.AddEntry(new VaultEntry { Title = title, Password = "kept" });
                    vault.RemoveEntry(new EntryName(string.Empty, title));
                }

                return true;
            },
            made => made).Outcome);
        _session.Lock(VaultLockReason.Manual);
        Unlock();
        Directory.Delete(Backups, recursive: true);
        using var trash = new TrashViewModel(_session, _countdown);
        trash.Rows.ToList().ForEach(trash.SelectedRows.Add);
        trash.Selected = trash.Rows[0];
        var before = Shape();
        var restore = Break();

        await ActAsync();

        Assert.NotNull(trash.Error);
        Assert.Null(trash.Notice);
        Assert.Equal(3, trash.Rows.Count);
        Assert.Equal(before, Shape());
        Assert.Equal(before, OpenShape());

        restore();
        ChangeSomethingElse();
        Assert.Contains("trash 3", Shape(), StringComparison.Ordinal);

        await ActAsync();

        Assert.Null(trash.Error);
        Assert.Contains("trash 0", Shape(), StringComparison.Ordinal);
        Assert.Equal(erases ? 1 : 4, OnDisk().Count);

        async Task ActAsync()
        {
            if (!erases)
            {
                await trash.RestoreCommand.ExecuteAsync(null);
                return;
            }

            if (!trash.IsConfirming)
            {
                trash.PurgeCommand.Press();
            }

            await trash.ConfirmPurgeCommand.ExecuteAsync(null);
        }
    }

    // One line for each item outside the folder the unrelated save writes to: its own values, its tags, its attachments, its revisions and whether it is left out.
    private static string Shape(Vault vault) => string.Join('\n', vault.ReadEntries()
        .Where(entry => entry.GroupPath != "elsewhere")
        .Select(entry => (Entry: entry, Name: EntryName.Of(entry)))
        .Select(item => $"{item.Entry.Title}|{item.Entry.Username}|{string.Join(',', vault.Tags(item.Name) ?? [])}|{string.Join(',', vault.Attachments(item.Name)!.Select(attached => attached.Name))}|{vault.ReadHistory(item.Name)!.Count}|{vault.ReadExclusions(item.Name)!.LeftOutOfChecks}")
        .Append($"trash {vault.ReadRecycled().Count}"));

    private string Shape()
    {
        using var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        return Shape(vault);
    }

    private string OpenShape() => _session.Read(Shape, string.Empty);

    private NewItemViewModel Filled(string title)
    {
        var form = NewItemForm.Open(_entries, title);
        form.Username = "me";
        form.Notes = "typed notes";

        foreach (var c in "typed-password")
        {
            form.Password.Type(c);
        }

        return form;
    }

    private void ChangeSomethingElse() =>
        Assert.Equal(WriteOutcome.Saved, _session.Write(vault => vault.AddTag(_example, "later"), added => added).Outcome);

    /// <summary>Makes the next save fail for a reason outside keypaste.</summary>
    /// <returns>What takes the reason away.</returns>
    private Action Break(string cause = "no room for the copy kept first")
    {
        switch (cause)
        {
            case "the folder is gone":
                var held = Path.GetDirectoryName(_fixture.Path_)!;
                Directory.Move(held, held + ".aside");
                return () => Directory.Move(held + ".aside", held);
            case "the folder can't be written":
                var folder = Path.GetDirectoryName(_fixture.Path_)!;
                var mode = OperatingSystem.IsWindows() ? default : File.GetUnixFileMode(folder);
                SetMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                return () => SetMode(folder, mode);
            default:
                File.WriteAllText(Backups, "not a directory");
                return () => File.Delete(Backups);
        }
    }

    private static void SetMode(string folder, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, mode);
        }
    }

    private IReadOnlyList<VaultEntry> OnDisk(string? path = null)
    {
        using var vault = ClaimedVault.Open(path ?? _fixture.Path_, TempVault.Password);
        return vault.ReadEntries();
    }

    private void Unlock(string? path = null)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(path ?? _fixture.Path_, master.Value));
    }
}
