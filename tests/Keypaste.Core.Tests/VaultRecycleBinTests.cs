using Keypaste.Core.Approval;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Deleting an entry and erasing a value are separate acts: an ordinary delete is recoverable, and
/// erasing is a second deliberate step through the bin.
/// </summary>
/// <remarks>
/// <para>
/// Two claims carry the rest. <b>A recycled entry is still in the file</b>, with its identity, its
/// fields and its history, or nothing can put it back. <b>Nothing that reads the vault can see
/// it</b> — not a listing, not a lookup, not an env injection and not a credential release — or a
/// deleted credential is still a live one.
/// </para>
/// <para>
/// The second claim is asserted at the seams that actually serve agents, not inferred from the
/// entry's path having moved out from under the default <c>env/**</c> exposure. An exposure of
/// <c>**</c> matches the bin's path too, so the path is not what protects anything.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class VaultRecycleBinTests : IDisposable
{
    internal const string MasterPassword = "correct horse battery staple";

    private static readonly EntryName _token = new("env/billing", "TOKEN");

    private readonly string _directory;

    public VaultRecycleBinTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-recyclebin-tests-").FullName;
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    // ---------------------------------------------------------------- deleting

    [Fact]
    public void RemoveEntry_MovesTheEntryToTheBin_RatherThanRemovingIt()
    {
        using var vault = Seeded(out _);

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));

        var recycled = Assert.Single(vault.ReadRecycled());
        Assert.Equal("TOKEN", recycled.Title, StringComparer.Ordinal);
        Assert.Equal("env/billing", recycled.OriginalGroupPath, StringComparer.Ordinal);
    }

    [Fact]
    public void Recycled_entries_of_one_name_are_told_apart_and_no_other_is()
    {
        using var vault = Seeded(out _);

        foreach (var (group, title, username, url) in ((string, string, string, string)[])
        [
            ("servers/one", "Mail", "alice", "https://mail.example"),
            ("servers/two", "Mail", "shared", "https://two.example"),
            ("servers/three", "Mail", "shared", "https://mail.example"),
            ("servers/four", "Router", "admin", "https://router.example"),
        ])
        {
            vault.AddEntry(new VaultEntry { Title = title, Username = username, Password = "value", Url = url, GroupPath = group });
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(group, title)));
        }

        var tells = vault.ReadRecycled().ToDictionary(row => row.OriginalGroupPath!, row => row.Tell, StringComparer.Ordinal);

        Assert.Equal("alice", tells["servers/one"]);
        Assert.Equal("two.example", tells["servers/two"]);
        Assert.Equal("", tells["servers/three"]);
        Assert.Null(tells["servers/four"]);
    }

    /// <summary>Of a web address only the site's host is told, since a password can stand in any other part of it, or alone in its place.</summary>
    [Theory]
    [InlineData("https://H.example:8443/x", "h.example")]
    [InlineData("https://192.0.2.7/admin", "192.0.2.7")]
    [InlineData("https://h.example/login?user=robot&password=Hunter2pw", "h.example")]
    [InlineData("h.example/login?password=Hunter2pw", "h.example")]
    [InlineData("https://h.example/#access_token=Hunter2pw", "h.example")]
    [InlineData("https://hooks.example/services/T0/B0/a1b2c3d4e5f6g7h8Hunter2pw", "hooks.example")]
    [InlineData("https://robot:Hunter2pw@h.example", "")]
    [InlineData("robot:Hunter2pw@h.example", "")]
    [InlineData("https://robot:Hunter2pw/x@h.example", "")]
    [InlineData("postgres://robot:Hunter2pw/x@h.example/db", "")]
    [InlineData("Server=h.example;User=robot;Password=Hunter2pw", "")]
    [InlineData(" https://robot:Hunter2pw@h.example", "")]
    [InlineData("\thttps://robot:Hunter2pw@h.example", "")]
    [InlineData("https://robot:Hunter2pw x@h.example", "")]
    [InlineData("https://robot:Hunter2pw/x@h.example/@team", "")]
    [InlineData("https://robot:Hunter2pw#x@h.example/@team", "")]
    [InlineData("//robot:Hunter2pw@h.example", "")]
    [InlineData("cmd://plink robot@h.example -pw Hunter2pw", "")]
    [InlineData("see https://robot:Hunter2pw@h.example", "")]
    [InlineData("Hunter2pw", "")]
    [InlineData("https://Hunter2pw/x@h.example", "")]
    [InlineData("https://robot:12345/x@h.example", "")]
    public void Only_the_host_of_a_web_address_tells_recycled_entries_apart(string url, string expected)
    {
        using var vault = Seeded(out _);

        foreach (var (group, address) in new[] { ("one", url), ("two", "https://plain.example") })
        {
            vault.AddEntry(new VaultEntry { Title = "Mail", Username = "shared", Password = "value", Url = address, GroupPath = group });
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(group, "Mail")));
        }

        Assert.Equal(expected, vault.ReadRecycled().Single(row => row.OriginalGroupPath == "one").Tell);
    }

    [Theory]
    [InlineData("sam", "sam ", true)]
    [InlineData("sam", "s\u200Bam", false)]
    [InlineData("sam", "sam\u200B", true)]
    [InlineData("sam", "sam\u3164", true)]
    [InlineData("sam smith", "sam\u00A0 smith", true)]
    [InlineData("sam", "Sam", false)]
    public void Usernames_that_look_alike_tell_nothing(string first, string second, bool alike)
    {
        var tells = SameNames.Tells([(first, ""), (second, "")]);

        Assert.Equal(alike ? ["", ""] : [first, second], tells);
    }

    /// <summary>
    /// A tombstone says an object was deleted, and a merge that believed one would delete the
    /// entry in the other copy of the vault. Recycling is not that; purging is.
    /// </summary>
    [Fact]
    public void Recycling_WritesNoTombstone_AndPurgingWritesOne()
    {
        using var vault = Seeded(out _);

        Assert.Equal(0, vault.TombstoneCount);

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
        Assert.Equal(0, vault.TombstoneCount);

        Assert.True(vault.PurgeRecycled(Assert.Single(vault.ReadRecycled()).Id));
        Assert.Equal(1, vault.TombstoneCount);
    }

    /// <summary>
    /// The identity comes back from the delete that produced it, so a caller offering to undo one
    /// does not have to work out which row it just made (the one-core rule in docs/ARCHITECTURE.md).
    /// </summary>
    [Fact]
    public void RemoveEntry_HandsBackTheIdentityTheBinNowListsForThatEntry()
    {
        using var vault = Seeded(out _);

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token, out var recycled));

        Assert.Equal(Assert.Single(vault.ReadRecycled()).Id, recycled);
        Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(recycled));
    }

    /// <summary>The Trash reads a deleted item's fields by its identity, named first and a value only when it is asked for.</summary>
    [Fact]
    public void A_recycled_items_fields_are_named_without_values_and_read_one_at_a_time()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "Host", out _));
        vault.CreateEntry(
            new VaultEntry { Title = "Resend", GroupPath = "Host", Username = "me", Password = "s3cret", Kind = ItemKind.ApiKey },
            [new FieldWrite("Region", "eu-west", Protect: false, Type: FieldType.Text), new FieldWrite("Token", "t0ken", Type: FieldType.Secret)],
            ["env:billing:prod"]);

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("Host", "Resend"), out var id));

        var item = vault.FindRecycled(id)!;
        Assert.Equal((id, ItemKind.ApiKey), (item.Id, item.Kind));
        var listed = Assert.Single(vault.ReadRecycled());
        Assert.Equal(ItemKind.ApiKey, listed.Kind);
        Assert.Equal(["env:billing:prod"], listed.Tags);
        Assert.Equal(["UserName", "Password"], item.StandardFields);
        Assert.Equal(["Region", "Token"], item.Fields.Select(field => field.Name));
        Assert.DoesNotContain("s3cret", item.ToString(), StringComparison.Ordinal);

        Assert.Equal("s3cret", vault.ReadRecycledField(id, "Password"));
        Assert.Equal("t0ken", vault.ReadRecycledField(id, "Token"));
        Assert.Null(vault.ReadRecycledField(id, "Absent"));
    }

    /// <summary>Only what is in the bin answers to a recycled identity: an item put back or erased no longer does.</summary>
    [Fact]
    public void A_restored_or_purged_item_can_not_be_read_by_its_old_identity()
    {
        using var vault = Seeded(out _);
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token, out var restored));
        Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(restored));
        Assert.Null(vault.FindRecycled(restored));
        Assert.Null(vault.ReadRecycledField(restored, "Password"));

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token, out var purged));
        Assert.True(vault.PurgeRecycled(purged));
        Assert.Null(vault.FindRecycled(purged));
        Assert.Null(vault.ReadRecycledField(purged, "Password"));
        Assert.Null(vault.FindRecycled(default));
    }

    [Fact]
    public void A_recycled_items_reference_still_names_its_source()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "Source", Password = "s3cret" });
        var uuid = vault.ReadEntries().Single().Uuid!;
        vault.CreateEntry(new VaultEntry { Title = "Follower" }, [new FieldWrite("Key", $"{{REF:P@I:{uuid}}}", Type: FieldType.Reference)], []);
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(string.Empty, "Follower"), out var id));

        Assert.Equal("Source", vault.FollowRecycledReference(id, "Key")!.Source!.Title);
        Assert.Null(vault.FollowRecycledReference(id, "Absent"));
    }

    /// <summary>
    /// Nothing to restore, so nothing is named. A caller checking the outcome first cannot act on
    /// an identity that stands for no row.
    /// </summary>
    [Fact]
    public void RemoveEntry_NamesNoIdentity_WhenItRecycledNothing()
    {
        using var vault = Seeded(out _);

        Assert.Equal(
            DeletionOutcome.NothingMatched,
            vault.RemoveEntry(new EntryName("env/billing", "ABSENT"), out var missing));

        Assert.Equal(default, missing);
        Assert.Empty(vault.ReadRecycled());

        vault.SetRecyclesDeletedEntries(false);

        Assert.Equal(DeletionOutcome.DeletedPermanently, vault.RemoveEntry(_token, out var erased));
        Assert.Equal(default, erased);
    }

    [Fact]
    public void AFreshVault_HasNothingToRecover()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);

        Assert.Empty(vault.ReadRecycled());
        Assert.Equal(0, vault.EmptyRecycleBin());
    }

    /// <summary>One bin, however many deletions: a second one would split the trash in two.</summary>
    [Fact]
    public void TwoDeletions_ShareOneBin()
    {
        using var vault = Seeded(out _);
        vault.AddEntry(new VaultEntry { Title = "OTHER", Password = "other", GroupPath = "env/billing" });

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/billing", "OTHER")));

        Assert.Equal(2, vault.ReadRecycled().Count);
    }

    // ---------------------------------------------------------------- surviving a reopen

    [Fact]
    public void ARecycledEntry_SurvivesAReopen_WithItsIdentityFieldsAndHistory()
    {
        var path = NewVaultPath();
        string? uuid;

        using (var vault = Seeded(out _, path))
        {
            uuid = vault.EntryUuid(_token);
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        var recycled = Assert.Single(reopened.ReadRecycled());

        Assert.Equal("env/billing", recycled.OriginalGroupPath, StringComparer.Ordinal);
        Assert.Equal(RestoreOutcome.Restored, reopened.RestoreRecycled(recycled.Id));

        Assert.Equal("v3", reopened.Find(_token)?.Password, StringComparer.Ordinal);
        Assert.Equal(uuid, reopened.EntryUuid(_token), StringComparer.Ordinal);
        Assert.Equal(
            ["v2", "v1", "v0"],
            reopened.ReadHistory(_token)!.Select(revision => revision.Fields.Password));
    }

    /// <summary>
    /// The identity has to be the entry's, not its place in a list. A reopened vault is free to
    /// return the trash in another order, and it is already settled that an index addresses one
    /// reading rather than a thing.
    /// </summary>
    [Fact]
    public void AnIdCapturedBeforeAReopen_StillNamesTheSameEntryAfterOne()
    {
        var path = NewVaultPath();
        RecycledEntryId id;

        using (var vault = Seeded(out _, path))
        {
            vault.AddEntry(new VaultEntry { Title = "FIRST", Password = "first", GroupPath = "env/billing" });
            vault.AddEntry(new VaultEntry { Title = "LAST", Password = "last", GroupPath = "env/billing" });

            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/billing", "FIRST")));
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/billing", "LAST")));

            id = vault.ReadRecycled().Single(row => string.Equals(row.Title, "TOKEN", StringComparison.Ordinal)).Id;
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);

        Assert.Equal(3, reopened.ReadRecycled().Count);
        Assert.Equal(RestoreOutcome.Restored, reopened.RestoreRecycled(id));

        Assert.Equal("v3", reopened.Find(_token)?.Password, StringComparer.Ordinal);
        Assert.DoesNotContain(reopened.ReadRecycled(), row => string.Equals(row.Title, "TOKEN", StringComparison.Ordinal));
    }

    /// <summary>The text form is what a separate process has to carry the identity in.</summary>
    [Fact]
    public void AnIdSurvivesBeingWrittenOutAndReadBack()
    {
        using var vault = Seeded(out _);
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));

        var id = Assert.Single(vault.ReadRecycled()).Id;

        Assert.True(RecycledEntryId.TryParse(id.ToString(), out var parsed));
        Assert.Equal(id, parsed);
        Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(parsed));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-an-id")]
    [InlineData("0123456789ABCDEF0123456789ABCDE")]
    [InlineData("0123456789ABCDEF0123456789ABCDEFF")]
    [InlineData("0123456789ABCDEF0123456789ABCDEZ")]
    public void TextThatIsNotAnId_IsRefused(string? text)
    {
        Assert.False(RecycledEntryId.TryParse(text, out var id));
        Assert.Equal(default, id);
    }

    // ---------------------------------------------------------------- staying out of sight

    [Fact]
    public void ARecycledEntry_IsAbsentFromEveryListingAndLookup()
    {
        using var vault = Seeded(out _);
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));

        Assert.Empty(vault.ReadEntries());
        Assert.Null(vault.Find(_token));
        Assert.Null(vault.Find("env/billing/TOKEN"));
        Assert.Null(vault.ReadHistory(_token));
        Assert.DoesNotContain(vault.ReadGroupPaths(), path => path.Contains("Recycle", StringComparison.Ordinal));
    }

    [Fact]
    public void ARecycledVariable_IsAbsentFromItsProject()
    {
        using var vault = Seeded(out _);
        ProjectVariables.Set(vault, "billing", "TOKEN", "v3");

        Assert.Single(EnvResolution.List(vault, "billing", "dev").Variables);

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(ProjectVariables.Home("billing")));

        Assert.Equal(EnvOutcome.NoProject, EnvResolution.List(vault, "billing", "dev").Outcome);
        Assert.Empty(ProjectCatalog.Read(vault).Projects);
    }

    /// <summary>
    /// The seam an MCP client's <c>list_entry_names</c> reaches. Exposed as <c>**</c> on purpose:
    /// the default <c>env/**</c> would stop matching the moved entry by accident, and an accident
    /// is not a control.
    /// </summary>
    [Fact]
    public void ARecycledEntry_IsNotListedToAnAgent_EvenUnderTheWidestExposure()
    {
        using var vault = Seeded(out _);
        vault.Save();
        var lister = new VaultEntryNameLister(() => vault);

        Assert.True(EntryExposure.TryCreate(["**"], out var exposure, out _));
        Assert.True(lister.TryList(exposure!, out var before, out _));
        Assert.Contains(before!, entry => entry.Name == _token);

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
        vault.Save();

        Assert.True(lister.TryList(exposure!, out var after, out _));
        Assert.Empty(after!);
    }

    /// <summary>The seam a <c>request_credential</c> reaches, on both of its calls.</summary>
    [Fact]
    public void ARecycledEntry_CannotBeResolvedOrReadForARelease()
    {
        using var vault = Seeded(out _);
        vault.Save();
        var source = new VaultCredentialSource(() => vault);

        Assert.True(source.TryResolve("env/billing/TOKEN", out _, out _));

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
        vault.Save();

        Assert.False(source.TryResolve("env/billing/TOKEN", out _, out var resolveFailure));
        Assert.Equal(CredentialFailure.NotFound, resolveFailure);

        Assert.False(source.TryRead(_token, "password", ReleaseForm.Value, out _, out var readFailure, out _));
        Assert.Equal(CredentialFailure.NotFound, readFailure);
    }

    /// <summary>
    /// The handle is derived from the name, so recycling changes it. Addressing a deleted entry by
    /// the handle it had is refused like any other way of naming it.
    /// </summary>
    [Fact]
    public void ARecycledEntry_CannotBeResolvedByTheHandleItHad()
    {
        using var vault = Seeded(out _);
        vault.Save();
        var handle = EntryHandle.For(_token);
        var source = new VaultCredentialSource(() => vault);

        Assert.True(source.TryResolve(handle, out _, out _));

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
        vault.Save();

        Assert.False(source.TryResolve(handle, out _, out var failure));
        Assert.Equal(CredentialFailure.NotFound, failure);
    }

    /// <summary>
    /// An entry written into the bin would be reported created and then be invisible to every read,
    /// and emptying the bin would destroy it.
    /// </summary>
    [Fact]
    public void AddEntry_IntoTheBin_IsRefusedAndWritesNothing()
    {
        using var vault = Seeded(out _);
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
        var groups = vault.ReadGroupPaths();

        Assert.Throws<VaultException>(() => vault.AddEntry(new VaultEntry { GroupPath = "Recycle Bin", Title = "Chase", Password = "x" }));
        Assert.Throws<VaultException>(() => vault.AddEntry(new VaultEntry { GroupPath = "Recycle Bin/Sub", Title = "Chase", Password = "x" }));

        Assert.Single(vault.ReadRecycled());
        Assert.Equal(groups, vault.ReadGroupPaths());
        Assert.Null(vault.Find(new EntryName("Recycle Bin", "Chase")));
    }

    // ---------------------------------------------------------------- restoring

    [Fact]
    public void RestoreRecycled_PutsTheEntryBackInTheGroupItCameFrom()
    {
        using var vault = Seeded(out _);
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));

        Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(Assert.Single(vault.ReadRecycled()).Id));

        Assert.Equal("v3", vault.Find(_token)?.Password, StringComparer.Ordinal);
        Assert.Empty(vault.ReadRecycled());
    }

    /// <summary>
    /// Two entries of one title in two groups is an ordinary case, and the case a trash addressed by
    /// name could not answer at all.
    /// </summary>
    [Fact]
    public void TwoEntriesSharingATitle_GoBackToTheirOwnGroups()
    {
        using var vault = Seeded(out _);
        vault.AddEntry(new VaultEntry { Title = "TOKEN", Password = "dev-value", GroupPath = "env/dev" });

        var dev = new EntryName("env/dev", "TOKEN");

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(dev));

        foreach (var row in vault.ReadRecycled())
        {
            Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(row.Id));
        }

        Assert.Equal("v3", vault.Find(_token)?.Password, StringComparer.Ordinal);
        Assert.Equal("dev-value", vault.Find(dev)?.Password, StringComparer.Ordinal);
    }

    /// <summary>A restore onto a name another entry has taken since puts it back under its own title, beside that entry, with its identity and history.</summary>
    [Fact]
    public void RestoreRecycled_KeepsItsOwnTitle_WhenAnotherEntryHasTakenIt()
    {
        var path = NewVaultPath();
        string uuid;

        using (var vault = Seeded(out _, path))
        {
            uuid = vault.EntryUuid(_token)!;
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token, out var id));
            vault.AddEntry(new VaultEntry { Title = "TOKEN", Password = "new-value", GroupPath = "env/billing" });

            Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(id));
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        var back = _token with { Uuid = uuid };

        Assert.Equal(2, reopened.ReadEntries().Count(entry => entry.GroupPath == "env/billing" && entry.Title == "TOKEN"));
        Assert.Equal("v3", reopened.Find(back)?.Password, StringComparer.Ordinal);
        Assert.Equal(3, reopened.ReadHistory(back)?.Count);
        Assert.Empty(reopened.ReadRecycled());
    }

    // RestoredToRoot needs another program to remove the group, so KeePassXC.RecycleBinTests proves it with keepassxc-cli rmdir.

    [Fact]
    public void RestoreRecycled_OnAnIdNothingAnswersTo_IsRefusedAndWritesNothing()
    {
        var path = NewVaultPath();

        using (var vault = Seeded(out _, path))
        {
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
            vault.Save();
        }

        AssertWritesNothing(path, vault =>
        {
            Assert.True(RecycledEntryId.TryParse("0123456789ABCDEF0123456789ABCDEF", out var absent));
            Assert.Equal(RestoreOutcome.NothingMatched, vault.RestoreRecycled(absent));
            Assert.False(vault.PurgeRecycled(absent));
        });
    }

    // ---------------------------------------------------------------- purging

    [Fact]
    public void PurgeRecycled_RemovesTheEntryAndItsHistoryForGood()
    {
        var path = NewVaultPath();

        using (var vault = Seeded(out _, path))
        {
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
            Assert.True(vault.PurgeRecycled(Assert.Single(vault.ReadRecycled()).Id));
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);

        Assert.Empty(reopened.ReadRecycled());
        Assert.Null(reopened.Find(_token));
        Assert.Null(reopened.ReadHistory(_token));
        Assert.Equal(1, reopened.TombstoneCount);
    }

    [Fact]
    public void EmptyRecycleBin_TakesEverythingAndKeepsTheTombstonesAlreadyThere()
    {
        using var vault = Seeded(out _);
        vault.AddEntry(new VaultEntry { Title = "OTHER", Password = "other", GroupPath = "env/billing" });

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
        Assert.True(vault.PurgeRecycled(Assert.Single(vault.ReadRecycled()).Id));
        Assert.Equal(1, vault.TombstoneCount);

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/billing", "OTHER")));

        Assert.Equal(1, vault.EmptyRecycleBin());
        Assert.Empty(vault.ReadRecycled());
        Assert.Equal(2, vault.TombstoneCount);
    }

    [Fact]
    public void EmptyRecycleBin_OnAnEmptyBin_RemovesNothing()
    {
        using var vault = Seeded(out _);

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
        Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(Assert.Single(vault.ReadRecycled()).Id));

        Assert.Equal(0, vault.EmptyRecycleBin());
        Assert.Equal(0, vault.TombstoneCount);
    }

    // ---------------------------------------------------------------- a vault with no bin

    /// <summary>
    /// KeePassXC writes the setting and a person can turn it off there. keypaste honours it rather
    /// than overriding it, and says so instead of pretending the delete was recoverable.
    /// </summary>
    [Fact]
    public void WhenTheVaultsBinIsOff_DeletingRemovesPermanently()
    {
        var path = NewVaultPath();

        using (var vault = Seeded(out _, path))
        {
            vault.SetRecyclesDeletedEntries(false);
            Assert.False(vault.RecyclesDeletedEntries);

            Assert.Equal(DeletionOutcome.DeletedPermanently, vault.RemoveEntry(_token));
            Assert.Empty(vault.ReadRecycled());
            Assert.Equal(1, vault.TombstoneCount);
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);

        Assert.False(reopened.RecyclesDeletedEntries);
        Assert.Null(reopened.Find(_token));
        Assert.Empty(reopened.ReadRecycled());
    }

    /// <summary>
    /// Turning the bin off later does not make what is already in it live again. The flag decides
    /// what a delete does; it is not a filter on the vault's contents.
    /// </summary>
    [Fact]
    public void TurningTheBinOff_DoesNotReviveWhatIsAlreadyInIt()
    {
        using var vault = Seeded(out _);

        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
        vault.SetRecyclesDeletedEntries(false);

        Assert.Empty(vault.ReadEntries());
        Assert.Null(vault.Find(_token));
        Assert.Single(vault.ReadRecycled());
    }

    [Fact]
    public void AFreshVault_Recycles()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);

        Assert.True(vault.RecyclesDeletedEntries);
    }

    // ---------------------------------------------------------------- a group another app or an earlier version recycled whole

    /// <summary>A group goes into the bin whole, and each item in it is listed with the path it had and when its group went.</summary>
    [Fact]
    public void AnItemOfARecycledGroup_IsListedWithThePathItHad_AndIsLiveNowhere()
    {
        var clock = new ManualClock();
        using var vault = Servers(out _, clock: clock);
        clock.Advance(TimeSpan.FromMinutes(1));

        vault.RecycleGroupUnchecked("servers");

        Assert.Equal(
            ["servers/db/B", "servers/web/A"],
            vault.ReadRecycled().Select(row => $"{row.OriginalGroupPath}/{row.Title}").Order(StringComparer.Ordinal));
        Assert.All(vault.ReadRecycled(), row => Assert.Equal(clock.GetUtcNow().UtcDateTime, row.DeletedUtc));

        Assert.DoesNotContain(vault.ReadGroupPaths(), group => group.StartsWith("servers", StringComparison.Ordinal));
        Assert.Empty(vault.ReadEntries());
        Assert.Empty(vault.Search("A"));
        Assert.Null(vault.Find(new EntryName("servers/web", "A")));
    }

    /// <summary>Each item comes back at the path it had; a group on the way the vault no longer has is made again, once.</summary>
    [Fact]
    public void RestoringItemsOfARecycledGroup_PutsEachBackAtItsPath_MakingItsGroupsOnce()
    {
        var path = NewVaultPath();

        using (var vault = Servers(out _, path))
        {
            vault.RecycleGroupUnchecked("servers");
            vault.Save();
        }

        using (var vault = ClaimedVault.Open(path, MasterPassword))
        {
            foreach (var row in vault.ReadRecycled().OrderBy(row => row.Title, StringComparer.Ordinal).Reverse())
            {
                Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(row.Id));
            }

            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);

        Assert.Equal(["servers", "servers/db", "servers/web"], reopened.ReadGroupPaths().Order(StringComparer.Ordinal));
        Assert.Equal("a-value", reopened.Find(new EntryName("servers/web", "A"))?.Password, StringComparer.Ordinal);
        Assert.Equal("b-value", reopened.Find(new EntryName("servers/db", "B"))?.Password, StringComparer.Ordinal);
        Assert.Empty(reopened.ReadRecycled());
    }

    /// <summary>Where the group that held the deleted one is itself gone into the bin, nothing says where to make it again.</summary>
    [Fact]
    public void AnItemWhoseRecycledGroupsParentIsGoneToo_ComesBackAtTheRoot()
    {
        using var vault = Servers(out _);

        vault.RecycleGroupUnchecked("servers/web");
        vault.RecycleGroupUnchecked("servers");

        var row = vault.ReadRecycled().Single(recycled => recycled.Title == "A");
        Assert.Null(row.OriginalGroupPath);

        Assert.Equal(RestoreOutcome.RestoredToRoot, vault.RestoreRecycled(row.Id));
        Assert.Equal("a-value", vault.Find(new EntryName(string.Empty, "A"))?.Password, StringComparer.Ordinal);
    }

    [Fact]
    public void RestoringAnItemOfARecycledGroup_OntoANameTakenAgain_ComesBackBesideIt()
    {
        using var vault = Servers(out _);
        vault.RecycleGroupUnchecked("servers");
        vault.AddEntry(new VaultEntry { Title = "A", Password = "new-value", GroupPath = "servers/web" });

        var row = vault.ReadRecycled().Single(recycled => recycled.Title == "A");
        Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(row.Id));
        Assert.Equal(2, vault.ReadEntries().Count(entry => entry.GroupPath == "servers/web" && entry.Title == "A"));
    }

    [Fact]
    public void AnItemOfARecycledGroup_IsPurgedLikeAnyOther()
    {
        using var vault = Servers(out _);
        vault.RecycleGroupUnchecked("servers");

        Assert.True(vault.PurgeRecycled(vault.ReadRecycled().Single(row => row.Title == "A").Id));

        Assert.Equal(1, vault.TombstoneCount);
        Assert.Equal("B", Assert.Single(vault.ReadRecycled()).Title, StringComparer.Ordinal);
    }

    /// <summary>A group whose items were all restored stays in the bin, empty, and emptying the bin still takes it and is a change to save.</summary>
    [Fact]
    public void EmptyingTheBin_TakesARecycledGroupLeftWithNoItem()
    {
        var path = NewVaultPath();

        using var vault = Seeded(out _, path);
        vault.Save();
        vault.RecycleGroupUnchecked("env/billing");
        Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(Assert.Single(vault.ReadRecycled()).Id));
        vault.Save();

        Assert.Equal(0, vault.EmptyRecycleBin());

        Assert.Equal(1, vault.TombstoneCount);
        Assert.Equal(SavedRead.Unsaved, vault.ReadSaved(out _));
    }

    /// <summary>KeePassXC's setting is honoured for a group as for an entry: with no bin, an empty group is deleted for good.</summary>
    [Fact]
    public void WhenTheVaultsBinIsOff_AnEmptyGroupIsDeletedForGood()
    {
        var path = NewVaultPath();

        using (var vault = Seeded(out _, path))
        {
            vault.SetRecyclesDeletedEntries(false);
            Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "empty", out _));
            vault.Save();

            Assert.Equal(GroupOutcome.Deleted, vault.DeleteGroup("empty"));
            Assert.Equal(1, vault.TombstoneCount);
            Assert.Empty(vault.ReadRecycled());
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);

        Assert.DoesNotContain("empty", reopened.ReadGroupPaths());
        Assert.Equal(1, reopened.TombstoneCount);
    }

    // ---------------------------------------------------------------- the save boundary

    /// <summary>
    /// A recycle is an ordinary edit to the vault, so it goes through the same refusal as any
    /// other: a file changed underneath is not overwritten, and the deletion is not lost quietly
    /// either — the open vault still holds it, unsaved.
    /// </summary>
    [Fact]
    public void ASaveRefusedAsChangedOnDisk_WritesNeitherTheRecycleNorAnythingElse()
    {
        var path = NewVaultPath();
        using (var vault = Seeded(out _, path))
        {
            vault.Save();
        }

        var bytes = File.ReadAllBytes(path);

        using (var vault = ClaimedVault.Open(path, MasterPassword))
        {
            using (var other = ClaimedVault.Open(path, MasterPassword))
            {
                other.AddEntry(new VaultEntry { Title = "ELSEWHERE", Password = "x", GroupPath = "env/dev" });
                other.Save();
            }

            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
            Assert.Throws<VaultChangedOnDiskException>(vault.Save);
        }

        Assert.NotEqual(bytes, File.ReadAllBytes(path));

        using var reopened = ClaimedVault.Open(path, MasterPassword);

        Assert.Equal("v3", reopened.Find(_token)?.Password, StringComparer.Ordinal);
        Assert.Empty(reopened.ReadRecycled());
        Assert.NotNull(reopened.Find(new EntryName("env/dev", "ELSEWHERE")));
    }

    [Fact]
    public void NothingIsOnDisk_UntilTheSave()
    {
        var path = NewVaultPath();

        using (var vault = Seeded(out _, path))
        {
            vault.Save();
        }

        var bytes = File.ReadAllBytes(path);

        using (var vault = ClaimedVault.Open(path, MasterPassword))
        {
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_token));
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);

        Assert.NotNull(reopened.Find(_token));
        Assert.Empty(reopened.ReadRecycled());
    }

    [Fact]
    public void ADisposedVault_AnswersNothing()
    {
        var vault = Seeded(out _);
        vault.Dispose();

        Assert.Throws<ObjectDisposedException>(() => vault.ReadRecycled());
        Assert.Throws<ObjectDisposedException>(() => vault.EmptyRecycleBin());
        Assert.Throws<ObjectDisposedException>(() => _ = vault.RecyclesDeletedEntries);
        Assert.Throws<ObjectDisposedException>(() => vault.RestoreRecycled(default));
        Assert.Throws<ObjectDisposedException>(() => vault.PurgeRecycled(default));
    }

    // ---------------------------------------------------------------- fixtures

    /// <summary>One entry with three earlier values behind it, which is what a recovery has to
    /// bring back whole.</summary>
    private Vault Seeded(out string path, string? at = null)
    {
        path = at ?? NewVaultPath();

        var vault = ClaimedVault.Create(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "TOKEN", Password = "v0", GroupPath = "env/billing" });

        for (var revision = 1; revision <= 3; revision++)
        {
            vault.UpdateEntry(new VaultEntry
            {
                Title = "TOKEN",
                Password = $"v{revision}",
                GroupPath = "env/billing",
            });
        }

        return vault;
    }

    /// <summary>Two entries in two groups under <c>servers</c>, saved.</summary>
    private Vault Servers(out string path, string? at = null, TimeProvider? clock = null)
    {
        path = at ?? NewVaultPath();

        var vault = ClaimedVault.Create(path, MasterPassword, clock ?? TimeProvider.System);
        vault.AddEntry(new VaultEntry { Title = "A", Password = "a-value", GroupPath = "servers/web" });
        vault.AddEntry(new VaultEntry { Title = "B", Password = "b-value", GroupPath = "servers/db" });
        vault.Save();
        return vault;
    }

    /// <summary>
    /// Runs a refused operation and checks it left nothing behind: not the file's bytes, not the
    /// open vault's own answers, and not what a save of that vault would then put on disk.
    /// </summary>
    private static void AssertWritesNothing(string path, Action<Vault> refused)
    {
        var bytes = File.ReadAllBytes(path);
        var before = Recycled(path);

        using (var vault = ClaimedVault.Open(path, MasterPassword))
        {
            refused(vault);

            Assert.Equal(bytes, File.ReadAllBytes(path));
            vault.Save();
        }

        Assert.Equal(before, Recycled(path));
    }

    private static List<string> Recycled(string path)
    {
        using var vault = ClaimedVault.Open(path, MasterPassword);

        return [.. vault.ReadRecycled().Select(row => $"{row.OriginalGroupPath}/{row.Title}").Order(StringComparer.Ordinal)];
    }

    private string NewVaultPath()
    {
        return System.IO.Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".kdbx");
    }
}
