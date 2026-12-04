using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The generator history and an item's remembered settings: what the vault keeps of the generator, where nothing lists it
/// (THREATS T-71).
/// </summary>
[Trait("Level", "Integration")]
public sealed class GeneratorHistoryTests : IDisposable
{
    private const string _sentinel = "SENTINEL-GENERATED-VALUE-7f3a";
    private static readonly EntryName _item = new("work", "github");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-generator-").FullName;
    private readonly string _path;
    private readonly Vault _vault;

    public GeneratorHistoryTests()
    {
        _path = Path.Combine(_directory, "vault.kdbx");
        _vault = ClaimedVault.Create(_path, VaultHistoryTests.MasterPassword);
        _vault.AddEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Username = "octo", Url = "https://github.com", Password = "old" });
        _vault.Save();
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void A_kept_value_reads_back_after_a_save_with_its_item()
    {
        var uuid = _vault.EntryUuid(_item);
        var id = Keep(_sentinel, uuid);
        _vault.Save();

        using var reopened = ClaimedVault.Open(_path, VaultHistoryTests.MasterPassword);
        var kept = Assert.Single(reopened.ReadGeneratorHistory());

        Assert.Equal(id, kept.Id);
        Assert.Equal(uuid, kept.ItemUuid);
        Assert.Equal(_sentinel, Value(reopened.ReadGenerated(id)));
    }

    [Fact]
    public void Values_a_browser_had_generated_are_kept_apart_and_never_push_out_the_person_s_own()
    {
        var own = Keep("the-person-s-own", null);

        for (var i = 0; i < Vault.BrowserGeneratorHistoryCap * 3; i++)
        {
            using var value = new SecretBuffer();
            value.Append($"browser-{i:D3}");
            _vault.KeepGeneratedForBrowser(value, "laptop");
        }

        var history = _vault.ReadGeneratorHistory();

        Assert.Contains(history, kept => kept.Id == own && kept.Browser is null);
        Assert.Equal(Vault.BrowserGeneratorHistoryCap, history.Count(kept => kept.Browser == "laptop"));
        Assert.Equal($"browser-{(Vault.BrowserGeneratorHistoryCap * 3) - 1:D3}", Value(_vault.ReadGenerated(history[0].Id)));
    }

    [Fact]
    public void A_value_kept_for_a_custom_field_reads_back_with_the_fields_name_and_a_password_with_none()
    {
        var uuid = _vault.EntryUuid(_item);
        using (var value = new SecretBuffer())
        {
            value.Append("field-value");
            _vault.KeepGenerated(value, uuid, "PIN");
        }

        Keep(_sentinel, uuid);
        _vault.Save();

        using var reopened = ClaimedVault.Open(_path, VaultHistoryTests.MasterPassword);
        var history = reopened.ReadGeneratorHistory();

        Assert.Equal("PIN", Assert.Single(history, kept => kept.Field is not null).Field);
        Assert.Single(history, kept => kept.Field is null);
    }

    [Fact]
    public void The_history_keeps_the_newest_hundred()
    {
        for (var i = 0; i < Vault.GeneratorHistoryCap + 5; i++)
        {
            Keep($"value-{i:D3}", null);
        }

        var history = _vault.ReadGeneratorHistory();

        Assert.Equal(Vault.GeneratorHistoryCap, history.Count);
        Assert.Equal($"value-{Vault.GeneratorHistoryCap + 4:D3}", Value(_vault.ReadGenerated(history[0].Id)));
        Assert.Equal("value-005", Value(_vault.ReadGenerated(history[^1].Id)));
    }

    /// <summary>A deleted value is tombstoned, so a merge from a copy that still holds it does not bring it back.</summary>
    [Fact]
    public void Forget_and_clear_delete_for_good_with_a_tombstone_each()
    {
        var first = Keep("one", null);
        Keep("two", null);
        Keep("three", null);
        var tombstones = _vault.TombstoneCount;

        Assert.True(_vault.ForgetGenerated(first));
        Assert.False(_vault.ForgetGenerated(first));
        Assert.Null(_vault.ReadGenerated(first));
        Assert.Equal(2, _vault.ClearGeneratorHistory());
        Assert.Empty(_vault.ReadGeneratorHistory());
        Assert.Equal(tombstones + 3, _vault.TombstoneCount);
        Assert.Equal(0, _vault.ClearGeneratorHistory());
    }

    /// <summary>
    /// A person's own group <c>.KeyPaste/generated</c> is not the history, which keypaste keeps in lower case: clearing the
    /// history leaves its entry, and only the history's values are deleted (F.156b).
    /// </summary>
    [Fact]
    public void Clearing_the_history_leaves_a_persons_group_named_in_another_case()
    {
        _vault.AddGroupUnchecked(string.Empty, ".KeyPaste");
        _vault.AddGroupUnchecked(".KeyPaste", "generated");
        var own = new EntryName(".KeyPaste/generated", "mine");
        _vault.AddEntry(new VaultEntry { GroupPath = own.GroupPath, Title = own.Title, Password = "the person's own" });
        Keep("kept", null);

        Assert.Equal(1, _vault.ClearGeneratorHistory());
        Assert.Equal("the person's own", _vault.Find(own)?.Password);
    }

    /// <summary>No list, search, agent listing, release, browser read or password report reaches the history (T-71).</summary>
    [Fact]
    public void Nothing_lists_or_releases_a_kept_value()
    {
        var id = Keep(_sentinel, null);
        _vault.Save();
        var kept = Assert.Single(_vault.ReadEntries(includeReserved: true), entry => entry.GroupPath == ReservedGroups.Generated);

        Assert.DoesNotContain(_vault.ReadEntries(), entry => ReservedGroups.IsReserved(entry.GroupPath));
        Assert.Empty(_vault.Search(kept.Title));
        Assert.Equal(SavedRead.Current, _vault.ReadSavedIndex(showsUsername: true, showsLinkedHosts: true, out var index));
        Assert.DoesNotContain(index!, entry => ReservedGroups.IsReserved(entry.Listing.Name.GroupPath));
        Assert.Equal(SavedRead.Current, _vault.ReadSavedBrowserItems(out var browserItems));
        Assert.DoesNotContain(browserItems!, item => ReservedGroups.IsReserved(item.Name.GroupPath));
        Assert.DoesNotContain(_vault.ReadPasswordHealth(), health => ReservedGroups.IsReserved(health.Entry.GroupPath));

        Assert.True(EntryExposure.TryCreate(["**"], out var everything, out var error), error);
        Assert.True(new Approval.VaultEntryNameLister(() => _vault).TryList(everything, out var names, out _));
        Assert.DoesNotContain(names, entry => ReservedGroups.IsReserved(entry.Name.GroupPath));
        Assert.Equal(ExposureReach.None, everything.Reach(new EntryName(ReservedGroups.Generated, kept.Title), []));
        Assert.Equal(_sentinel, Value(_vault.ReadGenerated(id)));
    }

    /// <summary>Each change keeps the item as it was in its history, which a merge needs to join another copy's change to it.</summary>
    [Fact]
    public void An_item_remembers_the_settings_last_used_for_it_keeping_a_revision_per_change()
    {
        var first = SecretRecipeJsonTests.Recipe("custom-characters");
        var last = SecretRecipeJsonTests.Recipe("custom-words");
        var revisions = _vault.ReadHistory(_item)!.Count;

        Assert.Null(_vault.ReadGeneratorSettings(_item));
        Assert.True(_vault.RememberGeneratorSettings(_item, first));
        Assert.True(_vault.RememberGeneratorSettings(_item, last));
        Assert.False(_vault.RememberGeneratorSettings(_item, last));
        _vault.Save();

        using var reopened = ClaimedVault.Open(_path, VaultHistoryTests.MasterPassword);
        Assert.Equal(last, reopened.ReadGeneratorSettings(_item));
        Assert.Equal(revisions + 2, reopened.ReadHistory(_item)!.Count);
    }

    [Fact]
    public void Settings_are_not_remembered_on_keypaste_s_own_records_or_a_missing_item()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = ReservedGroups.Tokens, Title = "t1", Password = "verifier" });

        Assert.False(_vault.RememberGeneratorSettings(new EntryName(ReservedGroups.Tokens, "t1"), SecretRecipe.Default));
        Assert.False(_vault.RememberGeneratorSettings(new EntryName("work", "absent"), SecretRecipe.Default));
        Assert.Throws<ArgumentException>(() => _vault.RememberGeneratorSettings(_item, SecretRecipe.For(PasswordRecipe.Default with { Length = 2 })));
    }

    private string Keep(string value, string? itemUuid)
    {
        using var buffer = new SecretBuffer();
        buffer.Append(value);
        return _vault.KeepGenerated(buffer, itemUuid);
    }

    private static string? Value(SecretBuffer? kept)
    {
        using (kept)
        {
            return kept is null ? null : new string(kept.Value);
        }
    }
}
