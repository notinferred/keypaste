using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Upgrades;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What an item is after a conflicted copy merges, and what is said of it.</summary>
[Trait("Level", "Integration")]
public sealed class MergeOutcomeTests : IDisposable
{
    private const string _password = "correct horse battery staple";

    private static readonly DateTimeOffset _start = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-outcome-").FullName;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string CopyPath => Path.Combine(_directory, "vault (conflicted copy 2026-11-09 120000).kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>An item in no project, put in the Trash on the copy, that the vault gave a new password later stays in its folder, whatever its title.</summary>
    [Theory]
    [InlineData("stripe")]
    [InlineData(".env")]
    [InlineData(".env.local")]
    public void An_item_changed_after_the_copy_put_it_in_the_Trash_stays(string title)
    {
        EntryName item = new("work", title);
        Make(vault => vault.AddEntry(new VaultEntry { Title = title, GroupPath = "work", Username = "user", Password = "first" }));
        Save(CopyPath, 1, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(item)));
        Save(VaultPath, 2, vault => Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(item, new ItemEdit { Password = "second" }).Outcome));

        var report = MergeCopy();

        using var merged = Open(VaultPath, 6);
        Assert.True(merged.ReadEntries().Any(entry => entry.Title == title), "in the Trash, places " + Places(report));
    }

    /// <summary>An old .env item the upgrade split goes to the Trash with the copy, its note whole, and the notice says when the vault changed it since.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_split_env_item_follows_the_copy_to_the_Trash_and_a_later_change_is_said(bool changed)
    {
        Make(_ => { });
        ForeignEdit.InFile(VaultPath, _password, database =>
        {
            database.RootGroup.CustomData.Remove(VaultFormat.Key);
            var env = new PwGroup(true, true, "env", PwIcon.Folder);
            var shop = new PwGroup(true, true, "shop", PwIcon.Folder);
            database.RootGroup.AddGroup(env, true);
            env.AddGroup(shop, true);
            var made = _start.UtcDateTime;
            var home = new PwEntry(true, true) { CreationTime = made, LastModificationTime = made, LocationChanged = made };
            home.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
            home.Strings.Set("FOO", new ProtectedString(true, "foo-1"));
            home.Strings.Set(PwDefs.NotesField, new ProtectedString(false, "first note"));
            home.AddTag("env:shop");
            shop.AddEntry(home, true);
        });
        File.Copy(VaultPath, CopyPath, overwrite: true);

        foreach (var path in new[] { VaultPath, CopyPath })
        {
            using var vault = Open(path, 1);
            VaultUpgrade.Run(vault);
        }

        Save(CopyPath, 2, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(Left(vault))));
        EntryName left;

        using (var vault = Open(VaultPath, 3))
        {
            left = Left(vault);

            if (changed)
            {
                Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(left, new ItemEdit { Notes = "second note" }).Outcome);
                vault.Save();
            }
        }

        var report = MergeCopy();

        Assert.Equal(changed ? [new MergeKeptItem(left, false, true)] : [], report.Kept.Select(Named));
        Assert.Equal(changed ? [] : [new MergePlace(left, MergePlaceOutcome.Recycled)], report.Places.Select(place => place with { Item = Bare(place.Item) }));
        Assert.Equal(changed ? "second note" : "first note", ForeignEdit.Read(VaultPath, _password, database =>
        {
            var item = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == left.Title);
            Assert.Equal(database.RecycleBinUuid, item.ParentGroup.Uuid);
            return item.Strings.ReadSafe(PwDefs.NotesField);
        }));

        static EntryName Bare(EntryName name) => new(name.GroupPath, name.Title);

        static MergeKeptItem Named(MergeKeptItem kept) => kept with { Item = Bare(kept.Item) };

        static EntryName Left(Vault vault)
        {
            var entry = vault.ReadEntries().Single(each => each.Title.StartsWith(".env", StringComparison.Ordinal));
            return new EntryName(entry.GroupPath, entry.Title);
        }
    }

    /// <summary>A computer that recorded a Secret still asks once a copy's shown type is merged, also after the vault is opened again; one that recorded nothing decides by the type stored.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task A_recorded_type_decides_after_a_merge(bool recorded, bool confirmedByAnother)
    {
        EntryName item = new("work", "stripe");
        Make(vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "stripe", GroupPath = "work", Username = "user", Password = "first" });
            vault.EditItem(item, new ItemEdit { Fields = [new FieldEdit(null, "Site", "https://hooks.test/abc", Protect: true, Type: FieldType.Secret)] });
        });

        if (recorded)
        {
            using var vault = Open(VaultPath, 1);
            var rules = Rules(vault);
            Assert.True(rules.TryRead(out _, out var problem), problem);
            Assert.True(rules.TryRecordSeen(out problem), problem);
            File.Copy(VaultPath, CopyPath, overwrite: true);
        }

        Save(CopyPath, 2, vault => Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(item, new ItemEdit { Fields = [new FieldEdit("Site", "Site", Protect: false, Type: FieldType.Url)] }).Outcome));
        Save(VaultPath, 3, vault => Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(item, new ItemEdit { Username = "kim" }).Outcome));

        if (confirmedByAnother)
        {
            Save(VaultPath, 4, vault => Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(item, new ItemEdit { Notes = "other" }).Outcome));
        }

        MergeCopy();

        using var merged = Open(VaultPath, 6);
        var site = merged.Fields(item)!.Single(field => field.Name == "Site");
        Assert.Equal((FieldType.Url, false), (site.Type, site.IsProtected));

        Assert.True(Rules(merged).TryChange(rules => TestRules.Connected(rules).Letting(FieldType.Url), out var unwritten), unwritten);
        FakeChannel channel = new() { Answer = ApprovalAnswer.Denied };
        using ApprovalGate gate = new(channel, new ManualClock(), ApprovalLimits.Default);
        ApproverHandler handler = new(new VaultCredentialSource(() => merged), new VaultEntryNameLister(() => merged), gate, Rules(merged));
        var reply = await handler.RequestAsync(
            new CredentialRequest
            {
                Entry = "work/stripe",
                Field = "Site",
                Reason = "read it",
                Exposure = ["**"],
                ClientName = "claude-code",
                ClientLabel = "claude-code",
            },
            "conn-1",
            TestContext.Current.CancellationToken);

        Assert.Equal(recorded ? (1, false) : (0, true), (channel.Asked, reply.Value is not null));
    }

    private static string Places(VaultMergeReport report) => string.Join(", ", report.Places.Select(place => $"{place.Item.Title} {place.Outcome}"));

    private SealedAgentRules Rules(Vault open) => new(AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, VaultPath)), () => open, new RulesWrite(), edit =>
    {
        edit(open);
        open.Save();
        return AgentSave.Saved;
    });

    private void Make(Action<Vault> fill)
    {
        using (var vault = ClaimedVault.Create(VaultPath, _password, new ManualClock(_start)))
        {
            fill(vault);
            vault.Save();
        }

        File.Copy(VaultPath, CopyPath, overwrite: true);
    }

    private static Vault Open(string path, int day) => ClaimedVault.Open(path, _password, new ManualClock(_start.AddDays(day)));

    private static void Save(string path, int day, Action<Vault> change)
    {
        using var vault = Open(path, day);
        change(vault);
        vault.Save();
    }

    private VaultMergeReport MergeCopy()
    {
        using var open = Open(VaultPath, 5);
        var merged = open.MergeConflictedCopy(CopyPath, save: true);
        Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, merged.Reason);
        return merged.Report!;
    }
}
