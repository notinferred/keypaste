using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>Edit › Undo: each change it reverses returns the vault, as the file holds it, to its state before.</summary>
[Trait("Level", "Integration")]
public sealed class UndoTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private readonly string _directory;
    private readonly string _vaultPath;
    private readonly AppVaultSession _session;
    private readonly AppAuthority _authority;
    private readonly List<string> _said = [];
    private readonly ClipboardCountdown _countdown;
    private readonly EntriesViewModel _entries;

    public UndoTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-undo-").FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using (var vault = ClaimedVault.Create(_vaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "production", GroupPath = "servers/live", Username = "root", Password = "p1" });
            vault.AddEntry(new VaultEntry { Title = "staging", GroupPath = "servers", Password = "p2" });
            vault.AddEntry(new VaultEntry { Title = "spare", GroupPath = "other", Password = "p3" });
            Assert.Equal(GroupOutcome.Created, vault.CreateGroup("servers", "empty", out _));
            vault.Save();
        }

        // The app's authority is what merges another program's save.
        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _directory);
        _authority = new AppAuthority(_session, null, () => new UnlockedScreens.NobodyAnswers());

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_vaultPath, master.Value));
        }

        _countdown = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
        _entries = new EntriesViewModel(_session, _countdown) { Toast = (said, _) => _said.Add(said) };
    }

    public void Dispose()
    {
        _entries.Dispose();
        _countdown.Dispose();
        _authority.Dispose();
        _session.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    public static TheoryData<string> Changes =>
    [
        "delete item", "duplicate item", "move item",
    ];

    [Theory]
    [MemberData(nameof(Changes))]
    public void Undo_returns_the_vault_to_its_state_before(string change)
    {
        var before = VaultState();

        Make(change);
        Assert.Null(_entries.Error);
        Assert.NotEqual(before, VaultState());
        Assert.True(_entries.CanUndo);

        _entries.UndoCommand.Press();

        Assert.Null(_entries.Error);
        Assert.False(_entries.CanUndo);
        Assert.Equal(before, VaultState());
    }

    /// <summary>Undo reverses the change whatever is open by then, and never closes a form with what was typed in it.</summary>
    [Theory]
    [InlineData("delete item", true)]
    [InlineData("duplicate item", true)]
    [InlineData("move item", true)]
    [InlineData("delete field", true)]
    [InlineData("delete item", false)]
    [InlineData("duplicate item", false)]
    [InlineData("move item", false)]
    [InlineData("delete field", false)]
    public void Undo_beside_an_open_form_says_so_and_leaves_what_was_typed(string change, bool edits)
    {
        WriteFields();
        var before = VaultState() + ItemState();
        Make(change);
        Select("other/spare");

        if (edits)
        {
            _entries.Detail!.EditCommand.Press();
            _entries.Detail.DraftUsername = "half-typed";
        }
        else
        {
            _entries.BeginAddCommand.Press();
            _entries.NewItem!.Title = "half-typed";
        }

        var (pane, form) = (_entries.Detail, _entries.OpenForm);
        Assert.True(_entries.CanUndo);

        _entries.UndoCommand.Press();

        Assert.Null(_entries.Error);
        Assert.Equal(before, VaultState() + ItemState());
        Assert.Same(form, _entries.OpenForm);
        Assert.Same(pane, _entries.Detail);
        Assert.Equal("half-typed", edits ? _entries.Detail!.DraftUsername : _entries.NewItem!.Title);
        Assert.Equal([EntriesViewModel.UndoneBesideForm], _said);

        (edits ? _entries.Detail!.CancelCommand : _entries.CancelAddCommand).Execute(null);
        Assert.Equal("other/spare", _entries.Selected?.Path);
        Assert.Equal(["other/spare", "servers/live/production", "servers/staging"], _entries.Rows.Select(row => row.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Undoing_a_delete_shows_the_item_again_in_the_pane()
    {
        Make("delete item");
        Assert.Null(_entries.Detail);

        _entries.UndoCommand.Press();

        Assert.NotNull(_entries.Selected);
        Assert.NotNull(_entries.Detail);
    }

    [Theory]
    [InlineData("delete item", true)]
    [InlineData("duplicate item", false)]
    public void The_Restore_link_is_offered_for_a_delete_alone(string change, bool offered)
    {
        Make(change);

        Assert.Equal(offered, _entries.OffersRestore);
    }

    [Fact]
    public void A_delete_that_goes_to_the_bin_does_not_ask()
    {
        Select("servers/staging");
        _entries.DeleteCommand.Press();

        Assert.False(_entries.IsConfirmingDelete);
        Assert.DoesNotContain(_entries.Rows, row => row.Path == "servers/staging");
    }

    [Fact]
    public void Undoing_a_duplicate_deletes_it_as_any_delete_does()
    {
        Make("duplicate item");
        _entries.UndoCommand.Press();

        Assert.Single(_session.Unlocked!.ReadRecycled());
    }

    [Fact]
    public void A_later_write_from_anywhere_ends_the_undo_and_the_vault_keeps_it()
    {
        Make("duplicate item");
        Assert.True(_entries.CanUndo);

        var write = _session.Write(vault => vault.RemoveEntry(new EntryName("other", "spare"), out _), _ => true);
        Assert.Equal(WriteOutcome.Saved, write.Outcome);
        Assert.False(_entries.CanUndo);
        Assert.False(_entries.UndoCommand.CanExecute(null));

        using var reopened = ClaimedVault.Open(_vaultPath, _master);
        Assert.NotNull(reopened.Find("servers/staging (copy)"));
    }

    /// <summary>A deleted field comes back as it was, in its place, and the rest of the item with it as the file held it.</summary>
    [Theory]
    [InlineData("Host")]
    [InlineData("Region")]
    [InlineData("Runbook")]
    [InlineData("Zone")]
    [InlineData("UserName")]
    [InlineData("URL")]
    [InlineData("Notes")]
    public void Undo_puts_a_deleted_field_back_as_it_was(string field)
    {
        WriteFields();
        var before = ItemState();

        Delete(field);
        Assert.NotEqual(before, ItemState());
        _entries.UndoCommand.Press();

        Assert.Null(_entries.Error);
        Assert.Equal(before, ItemState());
    }

    /// <summary>What another program saved in the item around the deletion stays when the field comes back: Undo changes that field's line and no other.</summary>
    [Theory]
    [InlineData("Region", true, 1)]
    [InlineData("Region", true, 3)]
    [InlineData("Region", false, 1)]
    [InlineData("Region", false, 3)]
    [InlineData("URL", true, 1)]
    [InlineData("URL", true, 3)]
    [InlineData("URL", false, 1)]
    [InlineData("URL", false, 3)]
    [InlineData("Notes", true, 1)]
    [InlineData("Notes", false, 1)]
    public void Undo_of_a_deleted_field_keeps_what_another_program_saved(string field, bool savedFirst, int edits)
    {
        WriteFields();
        var before = ItemLines();
        Select("servers/staging");

        if (savedFirst)
        {
            SaveElsewhere(edits);
        }

        Delete(field);

        if (!savedFirst)
        {
            SaveElsewhere(edits);
            Assert.True(_session.Merge()!.Merged);
        }

        var deleted = ItemLines();
        Assert.Equal("THEIRS", Value("Zone"));
        Assert.DoesNotContain(before.Single(line => line.Field == field), deleted);

        _entries.UndoCommand.Press();

        Assert.Null(_entries.Error);
        var undone = ItemLines();
        Assert.Equal(before.Select(line => line.Field), undone.Select(line => line.Field));
        Assert.Equal(before.Single(line => line.Field == field), undone.Single(line => line.Field == field));
        Assert.Equal(deleted.Where(line => line.Field != field), undone.Where(line => line.Field != field));

        string? Value(string name)
        {
            using var vault = ClaimedVault.Open(_vaultPath, _master);
            return vault.ReadField(_staging, name);
        }
    }

    [Fact]
    public void A_group_is_not_restored_over_one_that_took_its_name()
    {
        var vault = _session.Unlocked!;
        Assert.Equal(GroupOutcome.Deleted, vault.DeleteGroup("other", out var deleted));
        Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "other", out _));

        Assert.Equal(GroupOutcome.DestinationOccupied, vault.RestoreDeletedGroup(deleted!));
    }

    private static readonly EntryName _staging = new("servers", "staging");

    private void WriteFields() => Assert.Equal(WriteOutcome.Saved, _session.Write(
        vault =>
        {
            Assert.True(vault.UpdateEntry(vault.Find(_staging)! with { Username = "ops", Url = "https://staging.example", Notes = "ask first" }));
            Assert.True(vault.SetFields(_staging,
            [
                new FieldWrite("Zone", "b", Type: FieldType.Text),
                new FieldWrite("Host", "10.0.0.4", Type: FieldType.Text),
                new FieldWrite("Runbook", "step one\nstep two", Type: FieldType.Note),
                new FieldWrite("Region", "eu-west"),
            ]));
            Assert.True(vault.SetNoteHidden(_staging, "Runbook", hidden: true));
            Assert.True(vault.SetNoteHidden(_staging, "Notes", hidden: true));
            using var content = new MemoryStream([1, 2, 3]);
            return vault.AddAttachment(_staging, "map.bin", content, out _);
        },
        written => written).Outcome);

    private void Delete(string field)
    {
        Select("servers/staging");
        var detail = _entries.Detail!;
        ItemField row = field switch
        {
            "UserName" => detail.UsernameField,
            "URL" => detail.UrlField,
            "Notes" => detail.NotesField,
            _ => detail.Fields.Single(held => held.Name == field),
        };
        row.RemoveCommand!.Press();
        detail.ConfirmRemoveFieldCommand.Press();
        Assert.Null(_entries.Error);
        Assert.True(_entries.CanUndo);
    }

    /// <summary>As another program writes the item: each edit a version of its own, and one save.</summary>
    private void SaveElsewhere(int edits)
    {
        using var other = ClaimedVault.Open(_vaultPath, _master);

        for (var edit = 1; edit <= edits; edit++)
        {
            Assert.True(other.SetFields(_staging, [new FieldWrite("Zone", edit == edits ? "THEIRS" : $"draft {edit}")]));
        }

        other.Save();
    }

    /// <summary>All of the item but its history, read back from the file: its values, each field's order, type, protection and hiding, its kind and its attachments.</summary>
    private string ItemState() => string.Join("\n", ItemLines());

    private List<(string Field, string Line)> ItemLines()
    {
        using var vault = ClaimedVault.Open(_vaultPath, _master);
        var entry = vault.Find(_staging)!;
        return
        [
            ("Kind", $"{entry.Kind}"),
            ("UserName", entry.Username),
            ("Password", entry.Password),
            ("URL", entry.Url),
            ("Notes", $"{entry.Notes}|{vault.NotesField(_staging)}"),
            .. vault.Fields(_staging)!.Select(field => (field.Name, $"{vault.ReadField(_staging, field.Name)}|{field}")),
            .. vault.Attachments(_staging)!.Select(attachment => (attachment.Name, $"{attachment}")),
        ];
    }

    private void Make(string change)
    {
        switch (change)
        {
            case "delete item":
                Select("servers/staging");
                _entries.DeleteCommand.Press();
                break;

            case "duplicate item":
                Select("servers/staging");
                _entries.DuplicateCommand.Press();
                break;

            case "move item":
                Select("servers/staging");
                _entries.Chosen = [_entries.Selected!];
                Assert.True(_entries.MoveChosenAsync("other").Finish());
                break;

            case "delete field":
                Delete("Region");
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, "no such change");
        }
    }

    private void Select(string path) => _entries.Selected = _entries.Rows.Single(row => row.Path == path);

    /// <summary>Every live item's place and values and every group, read back from the file.</summary>
    private string VaultState()
    {
        using var vault = ClaimedVault.Open(_vaultPath, _master);
        var items = vault.ReadEntries()
            .Select(entry => $"{entry.GroupPath}|{entry.Title}|{entry.Username}|{entry.Password}")
            .Order(StringComparer.Ordinal);

        return string.Join("\n", items.Concat(vault.ReadGroupPaths().Order(StringComparer.Ordinal)));
    }
}
