using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What another process may be answered from: an open vault only while it holds exactly what its
/// file holds, and every change reporting the entries it touched before it is saved.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultSavedStateTests : IDisposable
{
    private const string _masterPassword = "correct horse battery staple";

    private static readonly EntryName _token = new("env/billing", "TOKEN");
    private static readonly EntryName _other = new("env/billing", "OTHER");

    private readonly string _directory;
    private readonly string _path;

    public VaultSavedStateTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-saved-state-tests-").FullName;
        _path = Path.Combine(_directory, "vault.kdbx");
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void A_vault_that_was_never_saved_is_not_read()
    {
        using var vault = ClaimedVault.Create(_path, _masterPassword);
        vault.AddEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "v1" });

        Assert.Equal(SavedRead.Unsaved, vault.ReadSaved(out var entries));
        Assert.Null(entries);
    }

    [Fact]
    public void A_saved_vault_and_a_reopened_one_are_read_as_their_file_holds_them()
    {
        using (var vault = Seeded())
        {
            Assert.Equal(SavedRead.Current, vault.ReadSaved(out var entries));
            Assert.Equal("v1", Password(entries!, _token), StringComparer.Ordinal);
        }

        using var reopened = ClaimedVault.Open(_path, _masterPassword);

        Assert.Equal(SavedRead.Current, reopened.ReadSaved(out var again));
        Assert.Equal("v1", Password(again!, _token), StringComparer.Ordinal);
    }

    [Fact]
    public void A_change_is_not_read_until_it_is_saved()
    {
        using var vault = Seeded();

        vault.UpdateEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "v2" });

        Assert.Equal(SavedRead.Unsaved, vault.ReadSaved(out var entries));
        Assert.Null(entries);

        vault.Save();

        Assert.Equal(SavedRead.Current, vault.ReadSaved(out entries));
        Assert.Equal("v2", Password(entries!, _token), StringComparer.Ordinal);
    }

    [Fact]
    public void A_change_that_is_refused_leaves_the_vault_current_and_reports_nothing()
    {
        using var vault = Seeded();
        var edits = Watch(vault);

        Assert.Equal(OrganizeOutcome.DestinationMissing, vault.Relocate(_token, new EntryName("nowhere", "TOKEN"), out _));
        Assert.Equal(DeletionOutcome.NothingMatched, vault.RemoveEntry(new EntryName("env/billing", "MISSING")));
        Assert.False(vault.UpdateEntry(new VaultEntry { GroupPath = "env/billing", Title = "MISSING", Password = "x" }));

        Assert.Empty(edits);
        Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));
    }

    [Fact]
    public void A_file_another_writer_saved_is_refused_until_the_vault_is_opened_again()
    {
        using var vault = Seeded();

        using (var writer = ClaimedVault.Open(_path, _masterPassword))
        {
            writer.UpdateEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "external" });
            writer.Save();
        }

        Assert.Equal(SavedRead.ChangedOnDisk, vault.ReadSaved(out var entries));
        Assert.Null(entries);
        Assert.Equal(SavedRead.ChangedOnDisk, vault.ReadSaved(out _));

        using var reopened = ClaimedVault.Open(_path, _masterPassword);

        Assert.Equal(SavedRead.Current, reopened.ReadSaved(out entries));
        Assert.Equal("external", Password(entries!, _token), StringComparer.Ordinal);
    }

    [Fact]
    public void An_edit_whose_save_was_refused_is_never_read()
    {
        using var vault = Seeded();

        using (var writer = ClaimedVault.Open(_path, _masterPassword))
        {
            writer.UpdateEntry(new VaultEntry { GroupPath = _other.GroupPath, Title = _other.Title, Password = "external" });
            writer.Save();
        }

        var external = File.ReadAllBytes(_path);

        vault.UpdateEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "unsaved" });
        Assert.Throws<VaultChangedOnDiskException>(vault.Save);

        Assert.Equal(SavedRead.ChangedOnDisk, vault.ReadSaved(out var entries));
        Assert.Null(entries);
        Assert.Equal(external, File.ReadAllBytes(_path));
    }

    [Fact]
    public void A_reload_reads_what_another_writer_saved_and_saves_on_from_it()
    {
        using var vault = Seeded();
        ExternalSave(_token, "external");

        using var reloaded = vault.Reload(TestContext.Current.CancellationToken);

        Assert.Equal(SavedRead.ChangedOnDisk, vault.ReadSaved(out _));
        Assert.Equal(SavedRead.Current, reloaded.ReadSaved(out var entries));
        Assert.Equal("external", Password(entries!, _token), StringComparer.Ordinal);

        reloaded.UpdateEntry(new VaultEntry { GroupPath = _other.GroupPath, Title = _other.Title, Password = "o2" });
        reloaded.Save();

        using var reopened = ClaimedVault.Open(_path, _masterPassword);
        Assert.Equal(SavedRead.Current, reopened.ReadSaved(out entries));
        Assert.Equal("external", Password(entries!, _token), StringComparer.Ordinal);
        Assert.Equal("o2", Password(entries!, _other), StringComparer.Ordinal);
    }

    [Fact]
    public void A_reload_discards_a_change_whose_save_was_refused()
    {
        using var vault = Seeded();
        ExternalSave(_other, "external");
        vault.UpdateEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "unwritten" });
        Assert.Throws<VaultChangedOnDiskException>(vault.Save);

        using var reloaded = vault.Reload(TestContext.Current.CancellationToken);

        Assert.Equal(SavedRead.Current, reloaded.ReadSaved(out var entries));
        Assert.Equal("v1", Password(entries!, _token), StringComparer.Ordinal);
        Assert.Equal("external", Password(entries!, _other), StringComparer.Ordinal);
    }

    [Fact]
    public void A_reload_after_another_writer_changed_the_password_is_refused_and_changes_nothing()
    {
        using var vault = Seeded();
        using (var writer = ClaimedVault.Open(_path, _masterPassword))
        {
            const string next = "a different horse battery staple";
            Assert.Equal(
                VaultAccessOutcome.Changed,
                writer.ChangeAccess(new VaultAccessChange(true, AccessKeyfileChange.Keep), next, next).Outcome);
        }

        var bytes = File.ReadAllBytes(_path);

        Assert.Throws<InvalidMasterPasswordException>(() => vault.Reload(TestContext.Current.CancellationToken).Dispose());
        Assert.Equal(SavedRead.ChangedOnDisk, vault.ReadSaved(out _));
        Assert.Equal(bytes, File.ReadAllBytes(_path));
    }

    [Fact]
    public void A_reload_of_a_keyfile_vault_uses_the_keyfile_it_was_opened_with()
    {
        var keyfile = Path.Combine(_directory, "vault.key");
        File.WriteAllBytes(keyfile, [.. Enumerable.Range(1, 32).Select(i => (byte)i)]);
        using (var created = ClaimedVault.CreateWith(_path, _masterPassword, keyfile))
        {
            created.AddEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "v1" });
            created.Save();
        }

        using var vault = ClaimedVault.Open(_path, _masterPassword, keyfile);
        using (var writer = ClaimedVault.Open(_path, _masterPassword, keyfile))
        {
            writer.UpdateEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "external" });
            writer.Save();
        }

        File.WriteAllBytes(keyfile, [.. Enumerable.Range(101, 32).Select(i => (byte)i)]);

        using var reloaded = vault.Reload(TestContext.Current.CancellationToken);

        Assert.Equal(SavedRead.Current, reloaded.ReadSaved(out var entries));
        Assert.Equal("external", Password(entries!, _token), StringComparer.Ordinal);
    }

    [Fact]
    public void A_reload_of_a_deleted_file_fails_and_leaves_the_vault_as_it_was()
    {
        using var vault = Seeded();
        File.Delete(_path);

        Assert.Throws<VaultException>(() => vault.Reload(TestContext.Current.CancellationToken).Dispose());
        Assert.Equal(SavedRead.Unreadable, vault.ReadSaved(out _));
    }

    [Fact]
    public void A_custom_field_is_read_only_while_the_vault_matches_its_file()
    {
        using var vault = Seeded();
        Assert.True(vault.SetFields(_token, [new FieldWrite("API_KEY", "saved")]));
        vault.Save();

        Assert.Equal(SavedRead.Current, vault.ReadSavedField(_token, "API_KEY", out var value));
        Assert.Equal("saved", value);

        Assert.True(vault.SetFields(_token, [new FieldWrite("API_KEY", "unsaved")]));

        Assert.Equal(SavedRead.Unsaved, vault.ReadSavedField(_token, "API_KEY", out value));
        Assert.Null(value);
    }

    [Fact]
    public void A_custom_field_another_writer_saved_is_refused()
    {
        using var vault = Seeded();
        Assert.True(vault.SetFields(_token, [new FieldWrite("API_KEY", "saved")]));
        vault.Save();

        using (var writer = ClaimedVault.Open(_path, _masterPassword))
        {
            Assert.True(writer.SetFields(_token, [new FieldWrite("API_KEY", "external")]));
            writer.Save();
        }

        Assert.Equal(SavedRead.ChangedOnDisk, vault.ReadSavedField(_token, "API_KEY", out var value));
        Assert.Null(value);
    }

    [Fact]
    public void A_value_fills_in_from_its_item_only_while_the_vault_matches_its_file()
    {
        using var vault = Seeded();
        Assert.True(vault.SetFields(_token, [new FieldWrite("API_KEY", "saved")]));
        vault.Save();

        Assert.Equal(SavedRead.Current, vault.ReadSavedFill(_token, "{PASSWORD}:{S:API_KEY}", out var fill));
        Assert.NotNull(fill);
        Assert.Equal("v1:saved", fill.Value);
        Assert.Equal(["v1", "saved"], fill.Parts);

        Assert.True(vault.SetFields(_token, [new FieldWrite("API_KEY", "unsaved")]));

        Assert.Equal(SavedRead.Unsaved, vault.ReadSavedFill(_token, "{S:API_KEY}", out fill));
        Assert.Null(fill);
    }

    [Fact]
    public void A_value_whose_vault_another_writer_saved_is_not_filled_in()
    {
        using var vault = Seeded();
        ExternalSave(_token, "external");

        Assert.Equal(SavedRead.ChangedOnDisk, vault.ReadSavedFill(_token, "{PASSWORD}", out var fill));
        Assert.Null(fill);
    }

    [Fact]
    public void A_value_holding_no_placeholder_comes_back_as_it_is_without_its_item_being_read()
    {
        using var vault = Seeded();
        var missing = new EntryName("env/billing", "MISSING");

        Assert.Equal(SavedRead.Current, vault.ReadSavedFill(missing, "plain {text}", out var fill));
        Assert.NotNull(fill);
        Assert.Equal("plain {text}", fill.Value);
        Assert.Empty(fill.Parts);
        Assert.Equal("plain {text}", vault.FillPlaceholders(missing, "plain {text}")!.Value);

        Assert.Equal(SavedRead.Current, vault.ReadSavedFill(missing, "{PASSWORD}", out fill));
        Assert.Null(fill);
        Assert.Null(vault.FillPlaceholders(missing, "{PASSWORD}"));
    }

    [Fact]
    public void An_escaped_value_comes_back_with_its_escape_made_braces_without_its_item_being_read()
    {
        using var vault = Seeded();
        var missing = new EntryName("env/billing", "MISSING");

        Assert.Equal(SavedRead.Current, vault.ReadSavedFill(missing, @"\{PASSWORD\}", out var fill));
        Assert.Equal("{PASSWORD}", fill?.Value);
    }

    [Fact]
    public void Copying_a_draft_fills_from_the_item_without_following_a_reference_back_to_the_draft()
    {
        using var vault = Seeded();
        Assert.True(vault.SetFields(_token,
        [
            new FieldWrite("API_KEY", "old"),
            new FieldWrite("INDIRECT", "{S:API_KEY}"),
            new FieldWrite("PASSWORD_ALIAS", "{PASSWORD}"),
        ]));
        Assert.Equal("v1:old", vault.FillPlaceholders(_token, "{PASSWORD}:{S:INDIRECT}")!.Value);
        Assert.Equal("v1", vault.FillDraftPlaceholders(_token, "API_KEY", "{PASSWORD}")!.Value);
        Assert.Equal("old", vault.FillDraftPlaceholders(_token, "Password", "{S:INDIRECT}")!.Value);
        Assert.Equal("{PASSWORD}", vault.FillDraftPlaceholders(_token, "Password", @"\{PASSWORD\}")!.Value);
        Assert.Throws<ArgumentException>(() => vault.FillDraftPlaceholders(_token, string.Empty, "draft"));

        Refuses("Password", "{password}");
        Refuses("Password", "{S:Password}");
        Refuses("Password", "{S:PASSWORD_ALIAS}");
        Refuses("API_KEY", "{S:API_KEY}");
        Refuses("API_KEY", "{S:INDIRECT}");

        void Refuses(string field, string reference)
        {
            var result = vault.FillDraftPlaceholders(_token, field, "prefix" + reference + "suffix")!;
            Assert.Null(result.Value);
            Assert.Empty(result.Parts);
            Assert.EndsWith("leads back to itself", result.Refusal, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_draft_can_follow_another_items_field_but_no_alias_back_to_its_own()
    {
        using var vault = Seeded();
        var item = _token with { Uuid = vault.EntryUuid(_token) };
        var other = _other with { Uuid = vault.EntryUuid(_other) };
        Assert.True(vault.SetFields(_other,
        [
            new FieldWrite("REDIRECT", FieldReferences.To(item, "password"), Type: FieldType.Reference),
            new FieldWrite("API_KEY", "other key"),
        ]));
        Assert.True(vault.SetFields(_token,
        [
            new FieldWrite("API_KEY", "old key"),
            new FieldWrite("LOCAL_PASSWORD", FieldReferences.To(item, "password"), Type: FieldType.Reference),
            new FieldWrite("LOCAL_KEY", FieldReferences.To(item, "API_KEY"), Type: FieldType.Reference),
            new FieldWrite("VIA_OTHER", FieldReferences.To(other, "REDIRECT"), Type: FieldType.Reference),
            new FieldWrite("OTHER_PASSWORD", FieldReferences.To(other, "password"), Type: FieldType.Reference),
            new FieldWrite("OTHER_KEY", FieldReferences.To(other, "API_KEY"), Type: FieldType.Reference),
        ]));

        const string others = "{S:OTHER_PASSWORD}:{S:OTHER_KEY}";
        Assert.Equal("o1:other key", vault.FillDraftPlaceholders(_token, "Password", others)!.Value);
        Assert.Equal("o1:other key", vault.FillDraftPlaceholders(_token, "API_KEY", others)!.Value);
        Assert.Equal("old key", vault.FillDraftPlaceholders(_token, "Password", "{S:LOCAL_KEY}")!.Value);
        Assert.Equal("v1", vault.FillDraftPlaceholders(_token, "API_KEY", "{S:LOCAL_PASSWORD}")!.Value);
        Assert.Equal("v1:old key:v1", vault.FillPlaceholders(_token, "{S:LOCAL_PASSWORD}:{S:LOCAL_KEY}:{S:VIA_OTHER}")!.Value);
        Refuses("Password", "{S:LOCAL_PASSWORD}");
        Refuses("API_KEY", "{S:LOCAL_KEY}");
        Refuses("Password", "{S:VIA_OTHER}");

        void Refuses(string field, string alias)
        {
            var result = vault.FillDraftPlaceholders(_token, field, "before" + alias + "after")!;
            Assert.Null(result.Value);
            Assert.Empty(result.Parts);
            Assert.NotNull(result.Refusal);
        }
    }

    [Fact]
    public void A_revision_fills_in_its_password_from_its_own_fields()
    {
        using var vault = Seeded();
        Assert.True(vault.UpdateEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "{S:API_KEY}" }));
        Assert.True(vault.SetFields(_token, [new FieldWrite("API_KEY", "k1")]));
        Assert.True(vault.SetFields(_token, [new FieldWrite("API_KEY", "k2")]));

        Assert.Equal("k2", vault.FillPlaceholders(_token, "{S:API_KEY}")!.Value);
        Assert.Equal("k1", vault.FillPlaceholders(_token, 0, "{S:API_KEY}")!.Value);
        Assert.Equal(
            "holds the KeePass placeholder {S:…}, which names no field of its item",
            vault.FillPlaceholders(_token, 1, "{S:API_KEY}")!.Refusal);
        Assert.Equal("v1", vault.FillPlaceholders(_token, 2, "v1")!.Value);
        Assert.Null(vault.FillPlaceholders(_token, 3, "v1"));
    }

    /// <summary>
    /// A revision's password is filled in only while the revision at that position still holds it, judged under the
    /// lock its fields are read under, so an edit saved after the history was read fills in nothing from the wrong
    /// revision's fields.
    /// </summary>
    [Fact]
    public void A_password_the_revision_at_that_position_no_longer_holds_is_not_filled_in()
    {
        using var vault = Seeded();
        Assert.True(vault.UpdateEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "{S:API_KEY}" }));
        Assert.True(vault.SetFields(_token, [new FieldWrite("API_KEY", "k1")]));
        Assert.Equal("v1", vault.FillPlaceholders(_token, 1, "v1")!.Value);

        Assert.True(vault.SetFields(_token, [new FieldWrite("API_KEY", "k2")]));

        Assert.Null(vault.FillPlaceholders(_token, 1, "v1"));
        Assert.Null(vault.FillPlaceholders(_token, 0, "v1"));
        Assert.Null(vault.FillPlaceholders(_token, 0, "{S:API_KEY}x"));
        Assert.Equal("v1", vault.FillPlaceholders(_token, 2, "v1")!.Value);
    }

    [Fact]
    public void A_tagged_item_names_every_custom_field_and_reads_only_those_keypaste_releases()
    {
        using var vault = Seeded();
        Assert.True(vault.SetFields(_token, [new FieldWrite("API_KEY", "key"), new FieldWrite("Recovery codes", "codes")]));
        Assert.True(vault.SetFields(_other, [new FieldWrite("API_KEY", "other")]));
        Assert.True(vault.AddTag(_token, "env:billing"));
        vault.Save();

        Assert.Equal(SavedRead.Current, vault.ReadSavedEnv(out var snapshot));
        var entries = snapshot!.Entries;
        var tagged = entries.Single(entry => entry.Name == _token);

        Assert.Equal(["API_KEY", "Recovery codes"], tagged.FieldNames);
        Assert.Empty(entries.Single(entry => entry.Name == _other).FieldNames);
        Assert.Equal("v1/key", KeePassPlaceholders.Fill("{PASSWORD}/{S:API_KEY}", () => tagged.Placeholders).Value);
        Assert.Equal(
            "holds the KeePass placeholder {S:Recovery codes}, which names a field keypaste never releases",
            KeePassPlaceholders.Fill("{S:Recovery codes}", () => tagged.Placeholders).Refusal);
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_not_taken_as_unchanged()
    {
        using var vault = Seeded();

        File.Delete(_path);

        Assert.Equal(SavedRead.Unreadable, vault.ReadSaved(out var entries));
        Assert.Null(entries);
    }

    [Fact]
    public void Each_change_names_the_entries_it_touched_while_it_is_still_unsaved()
    {
        using var vault = Seeded();
        var states = new List<SavedRead>();
        var edits = new List<VaultEdit>();

        vault.Edited += (sender, edit) =>
        {
            edits.Add(edit);
            states.Add(vault.ReadSaved(out _));
        };

        vault.UpdateEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "v2" });
        Assert.Equal([_token], Assert.Single(edits).Entries);

        var moved = new EntryName("env/other", "MOVED");
        Assert.Equal(GroupOutcome.Created, vault.CreateGroup("env", "other", out _));
        Assert.Single(edits);

        Assert.Equal(OrganizeOutcome.RenamedAndMoved, vault.Relocate(_token, moved, out _));
        Assert.Equal([_token, moved], edits[^1].Entries);

        Assert.Equal(GroupOutcome.Renamed, vault.RenameGroup("env/billing", "finance", out _));
        Assert.Equal([_other, new EntryName("env/finance", "OTHER")], edits[^1].Entries);

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(moved, out var recycled));
        Assert.Equal([moved], edits[^1].Entries);

        Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(recycled));
        Assert.Equal([moved], edits[^1].Entries);

        Assert.True(vault.RestoreRevision(moved, 0));
        Assert.Equal([moved], edits[^1].Entries);

        vault.AddEntry(new VaultEntry { GroupPath = "env", Title = "NEW", Password = "n" });
        Assert.Equal([new EntryName("env", "NEW")], edits[^1].Entries);

        Assert.Equal(7, edits.Count);
        Assert.All(states, state => Assert.Equal(SavedRead.Unsaved, state));
        Assert.All(edits, edit => Assert.False(edit.IsEverything));
    }

    [Fact]
    public void A_group_rename_names_every_entry_beneath_it_before_and_after()
    {
        using var vault = Seeded();
        vault.AddEntry(new VaultEntry { GroupPath = "env/billing/deep", Title = "INNER", Password = "i" });
        vault.AddEntry(new VaultEntry { GroupPath = "env/billingx", Title = "SIBLING", Password = "s" });
        var edits = Watch(vault);

        Assert.Equal(GroupOutcome.Renamed, vault.RenameGroup("env/billing", "finance", out _));

        var touched = Assert.Single(edits).Entries;
        Assert.Equal(6, touched.Count);
        Assert.Contains(new EntryName("env/billing/deep", "INNER"), touched);
        Assert.Contains(new EntryName("env/finance/deep", "INNER"), touched);
        Assert.Contains(new EntryName("env/finance", "TOKEN"), touched);
        Assert.DoesNotContain(touched, name => name.Title == "SIBLING");
    }

    [Fact]
    public void An_access_change_touches_everything_and_leaves_the_vault_current_once_written()
    {
        using var vault = Seeded();
        var edits = Watch(vault);

        var result = vault.ChangeAccess(
            new VaultAccessChange(SetPassword: true, AccessKeyfileChange.Keep), "a new master password", "a new master password");

        Assert.Equal(VaultAccessOutcome.Changed, result.Outcome);
        Assert.True(Assert.Single(edits).IsEverything);
        Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));
    }

    private Vault Seeded()
    {
        var vault = ClaimedVault.Create(_path, _masterPassword);
        vault.AddEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "v1" });
        vault.AddEntry(new VaultEntry { GroupPath = _other.GroupPath, Title = _other.Title, Password = "o1" });
        vault.Save();
        return vault;
    }

    private void ExternalSave(EntryName name, string password)
    {
        using var writer = ClaimedVault.Open(_path, _masterPassword);
        writer.UpdateEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Password = password });
        writer.Save();
    }

    private static List<VaultEdit> Watch(Vault vault)
    {
        var edits = new List<VaultEdit>();
        vault.Edited += (_, edit) => edits.Add(edit);
        return edits;
    }

    private static string Password(IReadOnlyList<VaultEntry> entries, EntryName name) =>
        entries.Single(entry => EntryName.Of(entry) == name).Password;
}
