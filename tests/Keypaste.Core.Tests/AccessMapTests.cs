using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a sentence names is found by its ID in a real vault, through a rename, a move, a second record, a lost one and a project made again.</summary>
[Trait("Level", "Integration")]
public sealed class AccessMapTests : IDisposable
{
    private static readonly Who _agent = Who.Agent("claude-code");
    private static readonly RuledType _secret = new(FieldType.Secret);
    private static readonly EntryName _login = new("Work/AWS", "console");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-access-map-").FullName;
    private readonly Vault _vault;

    public AccessMapTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);
        ProjectVariables.Set(_vault, "shop", "API_KEY", "dev-key");
        ProjectVariables.Set(_vault, "shop", "prod", "API_KEY", "prod-key");
        ProjectVariables.Set(_vault, "blog", "API_KEY", "blog-key");
        _vault.AddEntry(new VaultEntry { GroupPath = _login.GroupPath, Title = _login.Title, Password = "login" });
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void ARenamedProject_KeepsItsNever()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Never(Shop), Yes(AccessPlace.Everywhere))).Sentences;
        Rename("shop", "store");
        ProjectVariables.Set(_vault, "store", "staging", "LATER", "x");
        var now = Follow(kept);

        Assert.All(new[] { "dev", "prod", "staging" }, stage => Assert.Equal(AccessRule.Block, Decide(now, Home("store", stage))));
        Assert.Empty(now.Attention);
        ProjectRecords.Ensure(_vault, "blog");
        Assert.Equal(AccessRule.Allow, Decide(Follow(now.Sentences), Home("blog")));
    }

    [Fact]
    public void ARenamedProject_KeepsItsYes()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Yes(Shop), Yes(PlaceOf("blog")) with { Id = "blog" })).Sentences;
        Rename("shop", "store");
        Rename("blog", "news");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Allow, Decide(now, Home("store", "prod")));
        Assert.Equal(AccessRule.Allow, Decide(now, Home("news")));
        Assert.Empty(now.Attention);
    }

    /// <summary>A project renamed to the name of an empty one takes over nothing that was said of that one.</summary>
    [Fact]
    public void AnEmptyProjectsYes_DoesNotPassToOneThatTakesItsName()
    {
        ProjectRecords.EnsurePlace(_vault, "new", null);
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Yes(PlaceOf("new")))).Sentences;
        Rename("shop", "new");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Ask, Decide(now, Home("new")));
        Assert.Equal([new AccessAttention("yes", PlaceState.Ended)], now.Attention);
    }

    [Fact]
    public void ARenamedStage_KeepsItsSentences()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Never(PlaceOf("shop", "prod")), Yes(Shop))).Sentences;
        var rename = StageRename.Preview(_vault, "shop", "prod", "live");
        Assert.True(rename.TryApply(_vault, out var problem), problem);
        ProjectVariables.Set(_vault, "shop", "live", "LATER", "x");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Block, Decide(now, Home("shop", "prod")));
        Assert.Equal(AccessRule.Block, Decide(now, Home("shop", "live")));
        Assert.Equal(AccessRule.Allow, Decide(now, Home("shop")));
        Assert.Empty(now.Attention);
    }

    /// <summary>A tag changed in another app leaves the link to the stage it was in, so its never holds under the new tag and doesn't follow the item into dev.</summary>
    [Fact]
    public void AStageRetaggedElsewhere_KeepsItsNeverOnItsItems_AndNeverFollowsThemIntoDev()
    {
        var item = new EntryName("services", "shared");
        AddTagged(item.Title, "env:shop:prod", _vault);
        Assert.True(_vault.AddTag(item, "env:shop"));
        var kept = Follow(Written(Never(PlaceOf("shop", "prod")), Yes(Shop), Yes(AccessPlace.Everywhere) with { Id = "wide" })).Sentences;
        using var moved = Elsewhere(database => Entry(database, item.Title).Tags = ["env:shop", "env:shop:live"]);
        var now = LinkedAccess.Read(moved, Identity, kept);

        Assert.Equal(AccessRule.Block, Asking(now, IdOf(item), new KeyStage("shop", "live")).Decide(default).Answer);
        Assert.Equal(AccessRule.Block, Asking(now, IdOf(item)).Decide(default).Answer);
        Assert.Equal(AccessRule.Allow, Asking(now, IdOf(item), new KeyStage("shop", "dev")).Decide(default).Answer);
        Assert.Empty(now.Attention);
    }

    /// <summary>A yes takes the tag and the link together, so a tag another app wrote asks until the person confirms it, though a yes covers the project.</summary>
    [Fact]
    public void AnItemTaggedElsewhereIntoAnAllowedProject_AsksUntilConfirmed()
    {
        var item = new EntryName("services", "shared");
        AddTagged(item.Title, "env:blog", _vault);
        var kept = Follow(Written(Yes(Shop), Yes(AccessPlace.Everywhere) with { Id = "wide" })).Sentences;
        using var moved = Elsewhere(database => Entry(database, item.Title).Tags = ["env:shop"]);

        Assert.Equal(AccessRule.Ask, Asking(LinkedAccess.Read(moved, Identity, kept), IdOf(item)).Decide(default).Answer);
        Assert.Equal(AccessRule.Allow, Asking(LinkedAccess.Read(moved, Identity, kept), IdOf(Home("shop"))).Decide(default).Answer);

        // A yes for the item itself needs no project.
        var own = kept with { Access = [.. kept.Access, Yes(new AccessPlace { Vault = Id, Item = IdOf(item) }) with { Id = "own" }] };
        Assert.Equal(AccessRule.Allow, Asking(LinkedAccess.Read(moved, Identity, own), IdOf(item)).Decide(default).Answer);

        Assert.True(moved.ConfirmMemberships(item));
        Assert.Equal(AccessRule.Allow, Asking(LinkedAccess.Read(moved, Identity, kept), IdOf(item)).Decide(default).Answer);
    }

    /// <summary>Two copies that each made a record before they synced leave two projects of one name, and a never on either holds for both.</summary>
    [Fact]
    public void ANeverOnASecondRecordOfTheName_HoldsForTheFirstsItems()
    {
        ProjectRecords.Ensure(_vault, "shop");
        _vault.WriteProjectRecord(null, "shop", new Dictionary<string, string>
        {
            [ProjectRecordText.IdField] = "second23",
            [ProjectRecordText.NameField] = "shop",
            [ProjectRecordText.StagesField] = """[{"id":"stage234","name":"prod"}]""",
        });

        Assert.Equal(2, ProjectRecords.Read(_vault).Count(record => record.Name == "shop"));
        var never = Never(new AccessPlace { Vault = Id, Project = "second23", Stage = "stage234" });
        var kept = Follow(Written(never, Yes(AccessPlace.Everywhere))).Sentences;
        Rename("shop", "store");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Block, Decide(now, Home("store", "prod")));
        Assert.Equal(AccessRule.Allow, Decide(now, Home("store")));
        Assert.Empty(now.Attention);
    }

    /// <summary>A rename to a name that isn't production leaves the stage production until the person takes it out, also where the rules never saw it before.</summary>
    [Theory]
    [InlineData("""[{"id":"stage234","name":"live","formerly":["prod"]}]""", true)]
    [InlineData("""[{"id":"stage234","name":"live","formerly":["staging"]}]""", false)]
    [InlineData("""[{"id":"stage234","name":"prod"}]""", true)]
    public void AStageThatOnceHadAProductionName_IsProduction(string stages, bool expected)
    {
        _vault.WriteProjectRecord(null, "shop", new Dictionary<string, string>
        {
            [ProjectRecordText.IdField] = "second23",
            [ProjectRecordText.NameField] = "shop",
            [ProjectRecordText.StagesField] = stages,
        });

        var now = Follow(Written(Yes(AccessPlace.Everywhere)));

        Assert.Equal(expected, now.IsProduction("stage234"));
        Assert.False(Follow(now.WithProduction("stage234", isProduction: false)).IsProduction("stage234"));
    }

    [Fact]
    public void ANever_OutlivesItsRecord()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Never(Shop), Yes(AccessPlace.Everywhere))).Sentences;
        ForgetRecords();
        Assert.Empty(ProjectRecords.Read(_vault));

        Assert.Equal(AccessRule.Block, Decide(Follow(kept), Home("shop")));

        Rename("shop", "store");
        var now = Follow(kept);
        Assert.Equal(AccessRule.Block, Decide(now, Home("store")));
        Assert.Equal(AccessRule.Block, Decide(now, Home("store", "prod")));
        Assert.Equal([new AccessAttention("never", PlaceState.Held)], now.Attention);
    }

    [Fact]
    public void ANeverOfWhichNothingIsFound_LeavesNoYes()
    {
        var lost = Never(new AccessPlace { Vault = Id, Project = "nothere2", Names = new ProjectNames("gone", null) });
        var now = Follow(Written(lost, Yes(AccessPlace.Everywhere)));

        Assert.Equal(new AccessDecision(AccessRule.Ask, "never"), Asking(now, IdOf(Home("blog"))).Decide(default));
        Assert.Equal([new AccessAttention("never", PlaceState.Unknown)], now.Attention);

        // The person says what it was about, or that it goes.
        var pointed = Follow(now.Settled("never", PlaceOf("blog")));
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Decide(pointed, Home("blog")), Decide(pointed, Home("shop"))));
        Assert.Equal(AccessRule.Allow, Decide(Follow(now.Settled("never", null)), Home("blog")));

        // So does one about what may be seen, which would have refused every action, so it isn't seen either.
        var wide = Written(Yes(AccessPlace.Everywhere));
        var unseen = Follow(wide with { Seen = [.. wide.Seen, new SightSentence("unseen", Who.AllAgents, lost.Place, Sight.Never)] });
        Assert.Equal((AccessRule.Ask, (Sight.Unlisted, "unseen")), (Asking(unseen, IdOf(_login)).Decide(default).Answer, Asking(unseen, IdOf(_login)).Sees(default)));

        // The same loss leaves a yes covering nothing.
        Assert.Equal(AccessRule.Ask, Decide(Follow(Written(Yes(lost.Place))), Home("blog")));
    }

    /// <summary>A project made again under a name is another one, so neither a yes nor a never about the first is about it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProjectMadeAgain_InheritsNothing(bool wasSeenGone)
    {
        ProjectRecords.Ensure(_vault, "shop");
        AddTagged("shared", "env:shop", _vault);
        var yes = Follow(Written(Yes(Shop), Yes(PlaceOf("shop", "prod")) with { Id = "yes-prod" })).Sentences;
        var never = Follow(Written(Never(Shop), Yes(AccessPlace.Everywhere))).Sentences;
        Assert.Equal(AccessRule.Allow, Decide(Follow(yes), Home("shop", "prod")));

        var deletion = ProjectDeletion.Preview(_vault, "shop");
        Assert.True(deletion.TryApply(_vault, out var problem), problem);

        if (wasSeenGone)
        {
            yes = Follow(yes).Sentences;
            never = Follow(never).Sentences;
        }

        ProjectVariables.Set(_vault, "shop", "API_KEY", "another");
        ProjectVariables.Set(_vault, "shop", "prod", "API_KEY", "another");
        ProjectRecords.Ensure(_vault, "shop");

        var now = Follow(yes);
        Assert.Equal(AccessRule.Ask, Decide(now, Home("shop")));
        Assert.Equal(AccessRule.Ask, Decide(now, Home("shop", "prod")));
        Assert.Equal([new AccessAttention("yes", PlaceState.Ended), new AccessAttention("yes-prod", PlaceState.Ended)], now.Attention);
        Assert.Equal(AccessRule.Ask, Decide(Follow(now.Sentences), Home("shop")));

        var refused = Follow(never);
        Assert.Equal(AccessRule.Block, Decide(refused, new EntryName("services", "shared")));
        Assert.Equal(AccessRule.Allow, Decide(refused, Home("shop")));
        Assert.Equal([new AccessAttention("never", PlaceState.Held)], refused.Attention);

        // Written again, the yes is for the new project.
        Assert.Equal(AccessRule.Allow, Decide(Follow(now.With(Yes(Shop) with { Id = "again" })), Home("shop")));
    }

    /// <summary>A project emptied of its keys is the same project, and so is one allowed before it had any, until it is deleted.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AnEmptyProject_KeepsItsYesUntilItIsDeleted(bool hadItems, bool isDeleted)
    {
        var project = hadItems ? "shop" : "new";
        ProjectRecords.EnsurePlace(_vault, project, "prod");
        var place = PlaceOf(project);
        var kept = Follow(Written(Yes(place), Yes(PlaceOf(project, "prod")) with { Id = "yes-prod" }).Reading(_agent) with { Seen = [.. AccessSentences.Defaults.Seen, new SightSentence("seen", _agent, place, Sight.Shown)] }).Sentences;
        Empty(project);
        kept = Follow(kept).Sentences;

        if (isDeleted)
        {
            Assert.True(ProjectDeletion.Preview(_vault, project).TryApply(_vault, out var problem), problem);
        }

        ProjectVariables.Set(_vault, project, "prod", "API_KEY", "another");
        ProjectRecords.Ensure(_vault, project);
        var now = Follow(kept);

        Assert.Equal(isDeleted ? AccessRule.Ask : AccessRule.Allow, Decide(now, Home(project, "prod")));
        Assert.Equal(isDeleted ? ["yes", "yes-prod", "seen"] : [], now.Attention.Where(told => told.State == PlaceState.Ended).Select(told => told.Id));
    }

    [Fact]
    public void AYesForAStageWithNoKeys_CoversItsFirst_AndKeepsWhenItIsEmptied()
    {
        ProjectRecords.EnsurePlace(_vault, "blog", "staging");
        var kept = Follow(Written(Yes(PlaceOf("blog", "staging")))).Sentences;
        ProjectVariables.Set(_vault, "blog", "staging", "API_KEY", "first");
        kept = Follow(kept).Sentences;
        Assert.Equal(AccessRule.Allow, Decide(Follow(kept), Home("blog", "staging")));

        Assert.Equal(DeletionOutcome.Recycled, _vault.RemoveEntry(Home("blog", "staging")));
        kept = Follow(kept).Sentences;
        ProjectVariables.Set(_vault, "blog", "staging", "API_KEY", "another");
        Assert.Equal(AccessRule.Allow, Decide(Follow(kept), Home("blog", "staging")));
    }

    /// <summary>Another app that takes a project's record away leaves nothing to know the project by, even with its items there.</summary>
    [Fact]
    public void AProjectWhoseRecordIsGone_LosesItsYes()
    {
        ProjectRecords.Ensure(_vault, "blog");
        var kept = Follow(Written(Yes(PlaceOf("blog")))).Sentences;
        ForgetRecords();
        ProjectRecords.Ensure(_vault, "blog");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Ask, Decide(now, Home("blog")));
        Assert.Equal([new AccessAttention("yes", PlaceState.Ended)], now.Attention);
    }

    /// <summary>A deleted project's yes ends and its never stays; brought back from Trash it is new, and only the never comes along.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("prod")]
    public void AProjectRestoredFromTrash_HasANewId_WhichOnlyItsNeverFollows(string? stage)
    {
        var before = PlaceOf("shop", stage);
        var never = Follow(Written(Never(before), Yes(AccessPlace.Everywhere) with { Id = "wide" })).Sentences;
        var yes = Follow(Written(Yes(before))).Sentences;
        var isDeleted = stage is null ? ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem) : StageRemoval.Preview(_vault, "shop", stage).TryApply(_vault, out problem);
        Assert.True(isDeleted, problem);
        Assert.Equal([new AccessAttention("yes", PlaceState.Ended)], Follow(yes).Attention);
        Assert.Equal([new AccessAttention("never", PlaceState.Held)], Follow(never).Attention);

        foreach (var recycled in _vault.ReadRecycled())
        {
            Assert.Equal(RestoreOutcome.Restored, _vault.RestoreRecycled(recycled.Id));
        }

        var after = PlaceOf("shop", stage);
        Assert.NotEqual((before.Project, before.Stage), (after.Project, after.Stage));
        Assert.True(ProjectMemberships.Read(_vault).Knows(before.Stage ?? before.Project!));
        AddTagged("later", "env:shop:prod", _vault);
        var later = new EntryName("services", "later");

        Assert.Equal((AccessRule.Ask, AccessRule.Ask), (Decide(Follow(yes), Home("shop", "prod")), Decide(Follow(yes), later)));
        Assert.Equal((AccessRule.Block, AccessRule.Block), (Decide(Follow(never), Home("shop", "prod")), Decide(Follow(never), later)));
        Assert.Empty(Follow(never).Attention);

        // The item is a member again, so a yes written now covers it.
        Assert.Equal(AccessRule.Allow, Decide(Follow(Written(Yes(after))), Home("shop", "prod")));
        Assert.Equal(1, ProjectRecords.Read(_vault).Count(record => record.Name == "shop"));
    }

    [Fact]
    public void DeletingAProject_ThatWasNeverMade_WritesNothing()
    {
        Assert.False(ProjectRecords.Delete(_vault, "never-made"));
        Assert.False(ProjectDeletion.Preview(_vault, "never-made").ChangesVault);
        Assert.False(ProjectDeletion.Preview(_vault, "never-made").TryApply(_vault, out _));
    }

    [Fact]
    public void FollowingAgain_ChangesNothingUntilTheVaultDoes()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var folder = new AccessPlace { Vault = Id, Folder = FolderOf(_login) };
        var written = Written(Never(Shop), Yes(PlaceOf("shop", "prod")), Never(folder) with { Id = "folder" }) with { Seen = [new SightSentence("seen", _agent, Shop, Sight.Shown)] };
        var first = Follow(written);
        var second = Follow(first.Sentences);

        Assert.True(first.HasChanged);
        Assert.False(second.HasChanged);
        Assert.Same(first.Sentences, second.Sentences);

        ProjectVariables.Set(_vault, "blog", "OTHER", "x");
        Assert.False(Follow(first.Sentences).HasChanged);
        Rename("shop", "store");
        Assert.True(Follow(first.Sentences).HasChanged);
    }

    /// <summary>An item in Trash keeps the tag it had, so restoring it brings back a name that is no project's now, while its link says which project that was.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnItemRestoredUnderAFormerName_KeepsTheProjectsNever(bool wasFollowedBetween)
    {
        var (kept, item) = RestoredAfterRename(wasFollowedBetween, isNameTaken: false);
        var now = Follow(kept);

        Assert.Equal(new AccessDecision(AccessRule.Block, "never"), Asking(now, item).Decide(default));
        Assert.Equal(AccessRule.Block, Decide(now, Home("store")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnItemRestoredUnderANameTakenSince_IsStillUnderTheNever(bool wasFollowedBetween)
    {
        var (kept, item) = RestoredAfterRename(wasFollowedBetween, isNameTaken: true);
        var now = Follow(kept);

        Assert.Equal(AccessRule.Block, Asking(now, item).Decide(default).Answer);
        Assert.Equal(AccessRule.Allow, Decide(now, Home("shop")));
    }

    private (AccessSentences Kept, string Item) RestoredAfterRename(bool wasFollowedBetween, bool isNameTaken)
    {
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Never(Shop), Yes(AccessPlace.Everywhere))).Sentences;
        var item = IdOf(Home("shop", "prod"));
        Assert.Equal(DeletionOutcome.Recycled, _vault.RemoveEntry(Home("shop", "prod"), out var recycled));
        Rename("shop", "store");

        if (wasFollowedBetween)
        {
            kept = Follow(kept).Sentences;
        }

        if (isNameTaken)
        {
            ProjectVariables.Set(_vault, "shop", "OTHER", "x");
            ProjectRecords.Ensure(_vault, "shop");
        }

        Assert.Equal(RestoreOutcome.Restored, _vault.RestoreRecycled(recycled));
        return (kept, item);
    }

    /// <summary>One of the two names is no project's once the copies are merged, and the never holds under both, since each item's link says which project it is in.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AProjectRenamedDifferentlyInTwoCopies_KeepsItsNeverUnderBothNames(bool wasFollowedBetween)
    {
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Never(Shop), Yes(AccessPlace.Everywhere))).Sentences;
        _vault.Save();
        var copy = Path.Combine(_directory, "copy.kdbx");
        File.Copy(_vault.Path, copy);

        using (var other = ClaimedVault.Open(copy, EnvStoreTests.MasterPassword, new ManualClock(DateTimeOffset.UtcNow.AddHours(1))))
        {
            Rename("shop", "market", other);
            AddTagged("theirs", "env:market", other);
            other.Save();
        }

        Rename("shop", "store");
        AddTagged("ours", "env:store", _vault);

        if (wasFollowedBetween)
        {
            kept = Follow(kept).Sentences;
        }

        using var merged = ClaimedVault.Open(copy, EnvStoreTests.MasterPassword);
        Assert.Equal(VaultMergeOutcome.Merged, _vault.MergeInto(merged, out _));
        var now = LinkedAccess.Read(merged, Identity, kept);
        List<string> projects = ["shop", "store", "market"];
        List<MappedItem> items = [.. projects.SelectMany(project => ItemsOf(project, merged)).Distinct()];

        Assert.NotEmpty(ItemsOf("store", merged));
        Assert.NotEmpty(ItemsOf("market", merged));
        Assert.All(items, item => Assert.Equal(AccessRule.Block, Asking(now, item.Id).Decide(default).Answer));
    }

    /// <summary>A pattern that names a project keeps to that project, whoever has the name later.</summary>
    [Theory]
    [InlineData("tag:env:shop")]
    [InlineData("tag:env:shop:prod")]
    [InlineData("tag:env:shop:p*")]
    public void APatternThatNamesAProject_FollowsItsRename_AndNeverPassesToAnother(string pattern)
    {
        ProjectRecords.Ensure(_vault, "shop");
        var written = Written() with { Seen = AccessConversion.Seen(_agent.Name!, [pattern], Id, isReached: true) };
        var kept = Follow(written).Sentences;
        Assert.Equal(Sight.Shown, Sees(Follow(written), Home("shop", "prod")));
        Rename("shop", "store");
        ProjectVariables.Set(_vault, "shop", "prod", "API_KEY", "another");
        ProjectRecords.Ensure(_vault, "shop");
        var now = Follow(kept);

        Assert.Equal(Sight.Shown, Sees(now, Home("store", "prod")));
        Assert.Equal(pattern == "tag:env:shop" ? Sight.Shown : Sight.Unlisted, Sees(now, Home("store")));
        Assert.Equal(Sight.Unlisted, Sees(now, Home("shop", "prod")));
        Assert.Equal(Sight.Unlisted, Sees(now, Home("blog")));
    }

    [Fact]
    public void ADeletedProjectsNever_StillCoversTheItemsItsRecordLists()
    {
        var stripe = new EntryName("services", "Stripe");
        _vault.AddEntry(new VaultEntry { GroupPath = stripe.GroupPath, Title = stripe.Title });
        Assert.True(_vault.SetFields(stripe, [new FieldWrite("STRIPE_KEY", "sk")]));
        Assert.True(_vault.AddTag(stripe, "env:shop"));
        ProjectRecords.Ensure(_vault, "shop");
        var never = Follow(Written(Never(Shop), Yes(AccessPlace.Everywhere))).Sentences;
        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);

        Assert.Equal(AccessRule.Block, Decide(Follow(never), stripe));
        Assert.Equal(AccessRule.Allow, Decide(Follow(never), _login));
    }

    [Fact]
    public void ARenamedOrMovedFolder_KeepsItsSentences_AndADeletedOneCoversNothing()
    {
        var place = new AccessPlace { Vault = Id, Folder = FolderOf(_login) };
        var sentences = Written(Yes(place));
        Assert.Equal(AccessRule.Allow, Decide(Follow(sentences), _login));

        Assert.Equal(GroupOutcome.Renamed, _vault.RenameGroup("Work", "Office", out _));
        Assert.Equal(AccessRule.Allow, Decide(Follow(sentences), new EntryName("Office/AWS", "console")));

        Assert.Equal(GroupOutcome.Created, _vault.CreateGroup(string.Empty, "Archive", out _));
        Assert.Equal(GroupOutcome.Moved, _vault.MoveGroup("Office", "Archive", out _));
        var moved = new EntryName("Archive/Office/AWS", "console");
        Assert.Equal(AccessRule.Allow, Decide(Follow(sentences), moved));

        // One made under its old name is another folder.
        _vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "other" });
        Assert.Equal(AccessRule.Ask, Decide(Follow(sentences), new EntryName("Work", "other")));

        var item = IdOf(moved);
        Assert.Equal(GroupOutcome.Deleted, _vault.DeleteGroup("Archive/Office"));
        var now = Follow(sentences);
        Assert.Equal([new AccessAttention("yes", PlaceState.Missing)], now.Attention);
        Assert.Null(now.Request(_agent, AccessActions.Read, item, "password", _secret));
    }

    /// <summary>Nothing in the vault says what was in a folder that is gone, so its never leaves no yes until the person settles it, whatever was read before.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AFoldersNever_LeavesNoYesOnceTheFolderIsGone(bool wasFollowedBetween, bool wasACopyRead)
    {
        _vault.Save();
        var older = Path.Combine(_directory, "older.kdbx");
        File.Copy(_vault.Path, older);
        Assert.Equal(GroupOutcome.Created, _vault.CreateGroup(string.Empty, "Bank", out _));
        Assert.Equal(OrganizeOutcome.Moved, _vault.MoveEntry(_login, "Bank", out var login));
        var item = IdOf(login!);
        var sentences = Follow(Written(Never(new AccessPlace { Vault = Id, Folder = FolderOf(login!) }), Yes(AccessPlace.Everywhere))).Sentences;
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Decide(Follow(sentences), login!), Decide(Follow(sentences), Home("blog"))));
        Assert.Equal(DeletionOutcome.Recycled, _vault.RemoveEntry(login!, out var recycled));

        if (wasACopyRead)
        {
            using var copy = ClaimedVault.Open(older, EnvStoreTests.MasterPassword);
            var read = LinkedAccess.Read(copy, VaultIdentity.Of(_directory, older), sentences);
            Assert.Same(sentences, read.Sentences);
        }

        Assert.Equal(GroupOutcome.Deleted, _vault.DeleteGroup("Bank"));

        if (wasFollowedBetween)
        {
            sentences = Follow(sentences).Sentences;
        }

        Assert.NotEqual(RestoreOutcome.NothingMatched, _vault.RestoreRecycled(recycled));
        var now = Follow(sentences);
        Assert.Equal((AccessRule.Ask, AccessRule.Ask), (Asking(now, item).Decide(default).Answer, Decide(now, Home("blog"))));
        Assert.Equal([new AccessAttention("never", PlaceState.Unknown)], now.Attention);

        now = Follow(now.Settled("never", new AccessPlace { Vault = Id, Item = item }));
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Asking(now, item).Decide(default).Answer, Decide(now, Home("blog"))));
    }

    /// <summary>A yes for the very item decides over a folder's never once the folder is gone as it did while it was there, and a wider one asks.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AYesForAnItem_DecidesAsBefore_OnceARefusedFolderIsGone(bool isAnsweredAfter, bool isAboutSeeing)
    {
        var folder = FolderOf(_login);
        var item = IdOf(_login);
        var never = Never(new AccessPlace { Vault = Id, Folder = folder });
        var yes = Yes(new AccessPlace { Vault = Id, Item = item });
        var kept = Written([Yes(AccessPlace.Everywhere) with { Id = "wide" }, .. isAboutSeeing ? [] : new[] { never }, .. isAnsweredAfter ? [] : new[] { yes }]);
        kept = isAboutSeeing ? kept with { Seen = [.. kept.Seen, new SightSentence("never", Who.AllAgents, never.Place, Sight.Never)] } : kept;
        var expected = isAboutSeeing ? AccessRule.Ask : AccessRule.Allow;
        Assert.Equal(isAnsweredAfter || isAboutSeeing ? AccessRule.Block : AccessRule.Allow, Decide(Follow(kept), _login));

        Assert.Equal(DeletionOutcome.Recycled, _vault.RemoveEntry(_login, out var recycled));
        Assert.Equal(GroupOutcome.Deleted, _vault.DeleteGroup("Work"));
        Assert.NotEqual(RestoreOutcome.NothingMatched, _vault.RestoreRecycled(recycled));
        kept = isAnsweredAfter ? Follow(kept).With(yes) : kept;
        var now = Follow(kept);
        Assert.Equal((expected, AccessRule.Ask), (Asking(now, item).Decide(default).Answer, Decide(now, Home("blog"))));
        Assert.Equal([new AccessAttention("never", PlaceState.Unknown)], now.Attention);

        // Shown again, the item is what the person says; and one press ends the never.
        var shown = Follow(now.With(new SightSentence("shown", Who.AllAgents, yes.Place, Sight.Shown)));
        Assert.Equal(AccessRule.Allow, Asking(shown, item).Decide(default).Answer);
        now = Follow(now.Settled("never", null));
        Assert.Equal((AccessRule.Allow, AccessRule.Allow), (Asking(now, item).Decide(default).Answer, Decide(now, Home("blog"))));
        Assert.Empty(now.Attention);
    }

    /// <summary>Deleting a folder in keypaste asks once whether its nevers stay on its items, those of the folders inside it included, and leaves nothing unsettled.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFolderDeletedHere_LeavesItsNeverOnItsItems_OrEndsIt(bool staysOnItems)
    {
        var outer = FolderOf(_login);
        var inner = _vault.ReadAccessPlaces().Items.Single(held => string.Equals(held.Id, IdOf(_login), StringComparison.OrdinalIgnoreCase)).Folders[0];
        Assert.NotEqual(inner, outer);
        _vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "other", Password = "x" });
        var (login, other) = (IdOf(_login), IdOf(new EntryName("Work", "other")));
        var kept = Written(
            Never(new AccessPlace { Vault = Id, Folder = inner }) with { Id = "inner" },
            Never(new AccessPlace { Vault = Id, Folder = outer }),
            Yes(AccessPlace.Everywhere));
        kept = kept with { Seen = [.. kept.Seen, new SightSentence("seen", Who.Agent("codex"), new AccessPlace { Vault = Id, Folder = inner }, Sight.Never)] };
        var before = Follow(kept);
        Assert.Equal(["inner", "seen"], before.HeldByFolder(inner));
        Assert.Equal(["inner", "seen", "never"], before.HeldByFolder(outer));

        kept = before.WithoutFolder(outer, staysOnItems);
        Assert.Equal(GroupOutcome.Deleted, _vault.DeleteGroup("Work"));
        Assert.All(_vault.ReadRecycled(), recycled => Assert.Equal(RestoreOutcome.RestoredToRoot, _vault.RestoreRecycled(recycled.Id)));
        var now = Follow(kept);
        var expected = staysOnItems ? AccessRule.Block : AccessRule.Allow;
        Assert.Equal((expected, expected, AccessRule.Allow), (Asking(now, login).Decide(default).Answer, Asking(now, other).Decide(default).Answer, Decide(now, Home("blog"))));
        Assert.Equal(staysOnItems ? Sight.Never : Sight.Shown, now.Request(Who.Agent("codex"), AccessActions.Read, login, "KEY", _secret)!.Sees(default).Sight);
        Assert.Empty(now.Attention);
    }

    /// <summary>A folder's name is kept for the person, as it was when last read, and changes no answer.</summary>
    [Fact]
    public void ADeletedFoldersNever_StillNamesTheFolder()
    {
        var kept = Follow(Written(Never(new AccessPlace { Vault = Id, Folder = FolderOf(_login) }))).Sentences;
        string? Named(AccessSentences sentences) => sentences.Access.Single(sentence => sentence.Id == "never").Place.FolderName;
        Assert.Equal("Work", Named(kept));

        Assert.Equal(GroupOutcome.Renamed, _vault.RenameGroup("Work", "Office", out _));
        var renamed = Follow(kept);
        Assert.Equal(("Office", true), (Named(renamed.Sentences), renamed.HasChanged));
        Assert.DoesNotContain(renamed.With(Never(new AccessPlace { Vault = Id, Folder = FolderOf(new EntryName("Office/AWS", _login.Title)) }) with { Id = "again" }).Access, sentence => sentence.Id == "never");

        Assert.Equal(GroupOutcome.Deleted, _vault.DeleteGroup("Office"));
        var gone = Follow(renamed.Sentences);
        Assert.Equal([new AccessAttention("never", PlaceState.Unknown)], gone.Attention);
        Assert.Equal(Named(renamed.Sentences), Named(gone.Sentences));
    }

    /// <summary>Each copy made its own takes one of each never, however many copies say the same.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    public void EachCopy_TakesTheFirstsNeversOnce(int copies)
    {
        var place = new AccessPlace { Vault = Id, Item = IdOf(_login) };
        var kept = Follow(Written(Never(place), Never(place) with { Id = "field", Place = place with { Field = "KEY" }, OtherFields = ["OTHER"] })).Sentences;
        _vault.Save();

        for (var number = 0; number < copies; number++)
        {
            var path = Path.Combine(_directory, $"copy{number}.kdbx");
            File.Copy(_vault.Path, path);
            using var copy = ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
            var identity = VaultIdentity.Of(_directory, path);
            kept = LinkedAccess.Read(copy, identity, kept).Separate();

            // Read back from a file, no two sentences share a list.
            kept = kept with { Access = [.. kept.Access.Select(sentence => sentence with { OtherFields = [.. sentence.OtherFields] })] };
            Assert.Equal(AccessRule.Block, Asking(LinkedAccess.Read(copy, identity, kept), IdOf(_login)).Decide(default).Answer);
        }

        Assert.Equal(2 * (copies + 1), kept.Access.Count(held => !held.IsDefault));
        Assert.All(kept.Access.Where(held => held.Place.Field is not null), held => Assert.Equal([RequestSubject.OfField("OTHER")], held.OtherFields));
    }

    /// <summary>A stage renamed in another copy, and merged, is still the production it was read as here.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProductionStageRenamedElsewhere_StaysProduction(bool isNever)
    {
        ProjectVariables.Set(_vault, "shop", "prod", "API_KEY", "x");
        ProjectRecords.Ensure(_vault, "shop");
        _vault.Save();
        var item = IdOf(Home("shop", "prod"));
        var expected = isNever ? AccessRule.Block : AccessRule.Ask;
        var kept = Follow(isNever
            ? Written(Never(new AccessPlace { Stages = StageKind.Production }), Yes(AccessPlace.Everywhere))
            : Written(Yes(new AccessPlace { Stages = StageKind.Development }))).Sentences;
        Assert.Equal(expected, Asking(Follow(kept), item).Decide(default).Answer);

        var path = Path.Combine(_directory, "other.kdbx");
        File.Copy(_vault.Path, path);

        using (var other = ClaimedVault.Open(path, EnvStoreTests.MasterPassword, new ManualClock(DateTimeOffset.UtcNow.AddHours(1))))
        {
            Assert.True(StageRename.Preview(other, "shop", "prod", "live").TryApply(other, out var problem), problem);
            other.Save();
        }

        using var merged = ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
        Assert.Equal(VaultMergeOutcome.Merged, _vault.MergeInto(merged, out _));
        var now = LinkedAccess.Read(merged, Identity, kept);
        Assert.Equal(expected, Asking(now, item).Decide(default).Answer);
    }

    /// <summary>An item moved out of a folder that is still there leaves its never, as one taken out of a project does.</summary>
    [Fact]
    public void AnItemMovedOutOfAFolder_LeavesItsNever()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = _login.GroupPath, Title = "other" });
        var kept = Follow(Written(Never(new AccessPlace { Vault = Id, Folder = FolderOf(_login) }), Yes(AccessPlace.Everywhere))).Sentences;
        Assert.Equal(GroupOutcome.Created, _vault.CreateGroup(string.Empty, "Archive", out _));
        var item = IdOf(_login);
        Assert.Equal(OrganizeOutcome.Moved, _vault.MoveEntry(_login, "Archive", out _));
        var now = Follow(kept);

        Assert.Equal(AccessRule.Allow, Asking(now, item).Decide(default).Answer);
        Assert.Equal(AccessRule.Block, Decide(now, new EntryName(_login.GroupPath, "other")));
        Assert.Empty(now.Attention);
    }

    /// <summary>A file at a path no sentence was written for is another vault, however alike: the person says whether it was moved, which takes everything along, or copied, which takes no yes.</summary>
    [Fact]
    public void AVaultFileAtAnotherPath_GetsNoYes_AndItsRefusalsHold_UntilThePersonSaysWhich()
    {
        var kept = Follow(Written(Never(PlaceOf("shop", "prod")), Yes(Shop), Yes(AccessPlace.Everywhere) with { Id = "wide" })).Sentences;
        _vault.Save();
        var path = Path.Combine(_directory, "moved.kdbx");
        File.Copy(_vault.Path, path);
        using var opened = ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
        var there = VaultIdentity.Of(_directory, path);
        (AccessRule Dev, AccessRule Prod, AccessRule Login) Answers(LinkedAccess access) =>
            (Asking(access, IdOf(Home("shop"))).Decide(default).Answer, Asking(access, IdOf(Home("shop", "prod"))).Decide(default).Answer, Asking(access, IdOf(_login)).Decide(default).Answer);

        var unsaid = LinkedAccess.Read(opened, there, kept);
        Assert.Equal((Id, null), (Assert.Single(unsaid.MayBe).Id, unsaid.Vault));
        Assert.Same(kept, unsaid.Sentences);
        Assert.Throws<InvalidOperationException>(() => unsaid.With(Yes(AccessPlace.Everywhere)));
        Assert.Equal((AccessRule.Ask, AccessRule.Block, AccessRule.Ask), Answers(unsaid));

        var moved = LinkedAccess.Read(opened, there, unsaid.Moved(Id));
        Assert.Empty(moved.MayBe);
        Assert.Equal((AccessRule.Allow, AccessRule.Block, AccessRule.Allow), Answers(moved));
        Assert.Equal([new KnownVault(Id, there.Key, kept.Vaults[0].Root, there.Path)], Follow(moved.Sentences).MayBe);

        var copied = LinkedAccess.Read(opened, there, unsaid.Separate());
        Assert.Empty(copied.MayBe);
        Assert.NotEqual(Id, copied.Vault);
        Assert.Equal(AccessRule.Block, Answers(copied).Prod);
        Assert.Equal((AccessRule.Allow, "wide"), (Answers(copied).Dev, Asking(copied, IdOf(Home("shop"))).Decide(default).By));
        Assert.Equal((AccessRule.Allow, AccessRule.Block, AccessRule.Allow), Answers(Follow(copied.Sentences)));

        // A yes for the vault it was copied from is not for the copy.
        var pinned = LinkedAccess.Read(opened, there, unsaid.Separate() with { Access = [.. unsaid.Separate().Access.Where(sentence => sentence.Id != "wide")] });
        Assert.Equal((AccessRule.Ask, AccessRule.Block, AccessRule.Ask), Answers(pinned));

        using var another = ClaimedVault.Create(Path.Combine(_directory, "another.kdbx"), EnvStoreTests.MasterPassword);
        Assert.Empty(LinkedAccess.Read(another, VaultIdentity.Of(_directory, another.Path), kept).MayBe);
    }

    [Fact]
    public void AYesForOneVault_IsNotForAnotherMadeAtItsPath()
    {
        var kept = Follow(Written(Yes(new AccessPlace { Vault = Id }), Yes(AccessPlace.Everywhere) with { Id = "wide" })).Sentences;
        using var made = ClaimedVault.Create(Path.Combine(_directory, "made.kdbx"), EnvStoreTests.MasterPassword);
        made.AddEntry(new VaultEntry { GroupPath = _login.GroupPath, Title = _login.Title, Password = "x" });
        var item = made.EntryUuid(_login)!;
        var now = LinkedAccess.Read(made, Identity, kept);

        Assert.Equal((AccessRule.Ask, Id), (Asking(now, item).Decide(default).Answer, Assert.Single(now.MayBe).Id));

        // A vault of its own takes nothing of the one it replaced, whose sentences wait for that one.
        now = LinkedAccess.Read(made, Identity, now.Separate());
        Assert.Equal("wide", Asking(now, item).Decide(default).By);
        now = LinkedAccess.Read(made, Identity, now.With(Never(new AccessPlace { Vault = now.Vault, Item = item })));
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Asking(now, item).Decide(default).Answer, Decide(Follow(now.Sentences), _login)));

        // The first is found again elsewhere, and what was said of the second stays there.
        var elsewhere = VaultIdentity.Of(_directory, Path.Combine(_directory, "elsewhere.kdbx"));
        var moved = LinkedAccess.Read(_vault, elsewhere, LinkedAccess.Read(_vault, elsewhere, now.Sentences).Moved(Id));
        Assert.Equal((Id, AccessRule.Allow), (moved.Vault, Decide(moved, _login)));
        Assert.Equal(AccessRule.Block, Asking(LinkedAccess.Read(made, Identity, moved.Sentences), item).Decide(default).Answer);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStageCountedAsProduction_StaysSoWhenRestored(bool isNever)
    {
        ProjectVariables.Set(_vault, "shop", "live", "API_KEY", "x");
        var expected = isNever ? AccessRule.Block : AccessRule.Ask;
        var written = isNever
            ? Written(Never(new AccessPlace { Stages = StageKind.Production }), Yes(AccessPlace.Everywhere))
            : Written(Yes(new AccessPlace { Stages = StageKind.Development }));
        var kept = Follow(written with { Stages = [new KnownStage(PlaceOf("shop", "live").Stage!, IsProduction: true)] }).Sentences;
        Assert.Equal(expected, Decide(Follow(kept), Home("shop", "live")));

        Assert.True(StageRemoval.Preview(_vault, "shop", "live").TryApply(_vault, out var problem), problem);
        RestoreAll();
        Assert.Equal(expected, Decide(Follow(kept), Home("shop", "live")));
    }

    /// <summary>An item a deleted stage let go of stays refused as production, once another item brings the stage back as well.</summary>
    [Fact]
    public void AStageCountedAsProduction_StaysSoForWhatItLetGo()
    {
        ProjectVariables.Set(_vault, "shop", "live", "API_KEY", "x");
        AddTagged("shared", "env:shop:live", _vault);
        var shared = new EntryName("services", "shared");
        var kept = Written(Never(new AccessPlace { Stages = StageKind.Production }), Yes(AccessPlace.Everywhere)) with { Stages = [new KnownStage(PlaceOf("shop", "live").Stage!, IsProduction: true)] };
        Assert.Equal(AccessRule.Block, Decide(Follow(kept), shared));

        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);
        kept = Follow(kept).Sentences;
        Assert.Equal(AccessRule.Block, Decide(Follow(kept), shared));

        RestoreAll();
        Assert.Equal((AccessRule.Block, AccessRule.Block), (Decide(Follow(kept), shared), Decide(Follow(kept), Home("shop", "live"))));
    }

    /// <summary>An item tagged again into a project made under a deleted one's name is in that one alone, whatever it is called later; what the deleted one refused still holds.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnItemPutInAProjectMadeAgain_AsksNothingOfTheDeletedOne(bool isRefusedThere)
    {
        AddTagged("shared", "env:shop", _vault);
        var shared = new EntryName("services", "shared");
        ProjectRecords.Ensure(_vault, "shop");
        ProjectRecords.Ensure(_vault, "blog");
        var kept = Follow(Written(Never(PlaceOf(isRefusedThere ? "shop" : "blog")), Yes(AccessPlace.Everywhere))).Sentences;
        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);
        ProjectVariables.Set(_vault, "shop", "API_KEY", "another");
        Assert.True(_vault.AddTag(shared, "env:shop"));
        var expected = isRefusedThere ? AccessRule.Block : AccessRule.Allow;
        Assert.Equal(expected, Decide(Follow(kept), shared));

        Rename("shop", "store");
        Assert.Equal(expected, Decide(Follow(kept), shared));
        Assert.Equal(AccessRule.Allow, Decide(Follow(kept), Home("store")));
    }

    /// <summary>What was said of a project before it was deleted holds for it restored, until the person answers for the restored one.</summary>
    [Theory]
    [InlineData(AccessRule.Ask, null)]
    [InlineData(AccessRule.Block, null)]
    [InlineData(AccessRule.Ask, "prod")]
    [InlineData(AccessRule.Block, "prod")]
    public void AnAnswerForAProjectRestored_DecidesOverTheOneItCameWith(AccessRule before, string? stage)
    {
        AddTagged("shared", "env:shop:prod", _vault);
        var shared = new EntryName("services", "shared");
        var kept = Follow(Written(Yes(AccessPlace.Everywhere) with { Id = "wide" }, Yes(PlaceOf("shop", stage)) with { Id = "before", Answer = before })).Sentences;
        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);
        RestoreAll();
        Assert.Equal(before, Decide(Follow(kept), Home("shop", "prod")));

        kept = Follow(kept).With(Yes(PlaceOf("shop", stage)) with { Id = "after" });
        Assert.Equal(new AccessDecision(AccessRule.Allow, "after"), Asking(Follow(kept), IdOf(Home("shop", "prod"))).Decide(default));

        // What the deletion took out of the project, and the restore didn't put back, is still under the first.
        Assert.Equal(before, Decide(Follow(kept), shared));
    }

    [Fact]
    public void AYesThatEnded_StaysEnded_WhenAnOlderFileIsPutBack()
    {
        ProjectRecords.Ensure(_vault, "shop");
        _vault.Save();
        var path = Path.Combine(_directory, "older.kdbx");
        File.Copy(_vault.Path, path);
        var kept = Follow(Written(Yes(Shop))).Sentences;
        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);
        kept = Follow(kept).Sentences;

        using var older = ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
        var now = LinkedAccess.Read(older, Identity, kept);
        Assert.Equal(AccessRule.Ask, Asking(now, older.EntryUuid(Home("shop"))!).Decide(default).Answer);
        Assert.Equal([new AccessAttention("yes", PlaceState.Ended)], now.Attention);

        var again = now.With(Yes(AccessMaps.PlaceIn(older, Id, "shop")) with { Id = "again" });
        Assert.Equal(AccessRule.Allow, Asking(LinkedAccess.Read(older, Identity, again), older.EntryUuid(Home("shop"))!).Decide(default).Answer);
    }

    /// <summary>
    /// A tag kept through a rename in Trash spells another project's name once one takes it. Deleting that one, or taking the item out of
    /// it, takes it out of nothing else.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeavingAProject_LiftsNoNeverOfTheOneThatHadItsName(bool isDeleted)
    {
        AddTagged("shared", "env:shop", _vault);
        var shared = new EntryName("services", "shared");
        var kept = Follow(Written(Never(Shop), Yes(AccessPlace.Everywhere))).Sentences;
        var item = IdOf(shared);
        Assert.Equal(DeletionOutcome.Recycled, _vault.RemoveEntry(shared, out var recycled));
        Rename("shop", "store");
        ProjectVariables.Set(_vault, "shop", "API_KEY", "another");
        Assert.Equal(RestoreOutcome.Restored, _vault.RestoreRecycled(recycled));
        Assert.Equal(AccessRule.Block, Asking(Follow(kept), item).Decide(default).Answer);

        if (isDeleted)
        {
            Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);
        }
        else
        {
            Assert.True(_vault.RemoveTags(shared, ["env:shop"]));
        }

        Assert.Equal(AccessRule.Block, Asking(Follow(kept), item).Decide(default).Answer);
    }

    /// <summary>A key the person untags has left by their own hand, so the stage's never doesn't follow it; one a deleted stage let go of stays under it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnItemTakenOutOfAStage_LeavesItsNever_UnlessTheStageWasDeleted(bool isDeleted)
    {
        AddTagged("shared", "env:shop:prod", _vault);
        var shared = new EntryName("services", "shared");
        var kept = Follow(Written(Never(PlaceOf("shop", "prod")), Yes(AccessPlace.Everywhere))).Sentences;

        if (isDeleted)
        {
            Assert.True(StageRemoval.Preview(_vault, "shop", "prod").TryApply(_vault, out var problem), problem);
        }
        else
        {
            Assert.True(_vault.RemoveTags(shared, ["env:shop:prod"]));
        }

        var now = Follow(kept);
        Assert.Equal(isDeleted ? AccessRule.Block : AccessRule.Allow, Decide(now, shared));
        Assert.Equal(isDeleted ? [new AccessAttention("never", PlaceState.Held)] : [], now.Attention);
    }

    [Fact]
    public void ASentenceAboutOneVault_IsKeptAsItIsInAnother_AndReplacedByAnAnswerUnderTheNewName()
    {
        var kept = Follow(Written(Never(Shop), Yes(AccessPlace.Everywhere))).Sentences;
        var other = AccessMaps.Of("v2", [new ProjectRecord(Shop.Project!, "shop", [new ProjectStageId("otherdev", "dev")], [])], [new MappedItem("0f", new EntryName("env/shop", "x"), ["env:shop"], [])]).Follow(kept);

        Assert.Equal(kept.Access, other.Sentences.Access);
        Assert.Empty(other.Attention);
        Assert.Equal(AccessRule.Allow, Asking(other, "0f").Decide(default).Answer);

        Rename("shop", "store");
        var renamed = Follow(kept).With(Never(PlaceOf("store")) with { Id = "ask", Answer = AccessRule.Ask });
        Assert.DoesNotContain(renamed.Access, sentence => sentence.Id == "never");
    }

    /// <summary>
    /// An ask or never on a field follows it through each rename in keypaste, however late the sentences are read: the item keeps the names.
    /// A yes follows none, and a field made later under a name that is free again has no history, so it asks as one renamed in another app would.
    /// </summary>
    [Theory]
    [InlineData(AccessRule.Block)]
    [InlineData(AccessRule.Ask)]
    public void ARenamedField_KeepsWhatAsksOrRefuses(AccessRule answer)
    {
        AccessPlace On(string field) => new() { Vault = Id, Item = IdOf(_login), Field = field };
        AccessRule Of(LinkedAccess access, string field) => access.Request(_agent, AccessActions.Read, IdOf(_login), field, new RuledType(FieldType.Text))!.Decide(default).Answer;
        void Edit(params FieldEdit[] fields) => Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(_login, new ItemEdit { Fields = fields }).Outcome);

        Edit(new(null, "KEY", "k"), new(null, "ZONE", "z"), new(null, "OPEN", "o"));
        var kept = Follow(Written(Yes(new AccessPlace { Vault = Id }), Yes(On("OPEN")) with { Id = "open" })).With(Never(On("KEY")) with { Who = _agent, Answer = answer });
        Assert.Equal((answer, AccessRule.Allow), (Of(Follow(kept), "KEY"), Of(Follow(kept), "ZONE")));

        // Two fields trade names, which only the item can tell; the one that had the name and the one that has it are both held.
        Edit(new("KEY", "ZONE"), new("ZONE", "KEY"));
        Assert.Equal((answer, answer), (Of(Follow(kept), "KEY"), Of(Follow(kept), "ZONE")));

        Edit(new("ZONE", "TOKEN"), new("KEY", null));
        _vault.Save();
        var copy = Path.Combine(_directory, "copy.kdbx");
        File.Copy(_vault.Path, copy);
        using var again = ClaimedVault.Open(copy, EnvStoreTests.MasterPassword);
        var now = LinkedAccess.Read(again, Identity, kept);
        Assert.Equal((answer, AccessRule.Allow), (Of(now, "TOKEN"), Of(now, "OPEN")));
        Assert.Empty(now.Attention);

        Edit(new FieldEdit("TOKEN", null));
        Edit(new(null, "TOKEN", "new"), new("OPEN", "SHUT"));
        Assert.Equal(AccessRule.Ask, Of(Follow(kept), "TOKEN"));
        Assert.Contains(new AccessAttention("open", PlaceState.FieldGone), Follow(kept).Attention);
    }

    /// <summary>The upgrade gives each variable of a stage's home item its own, and what was set for it there goes along.</summary>
    [Fact]
    public void WhatWasSetForAVariable_FollowsItToItsOwnItem()
    {
        var path = Path.Combine(_directory, "earlier.kdbx");

        using (var made = ClaimedVault.Create(path, EnvStoreTests.MasterPassword))
        {
            made.Save();
        }

        var home = string.Empty;
        ForeignEdit.InFile(path, EnvStoreTests.MasterPassword, database =>
        {
            database.RootGroup.CustomData.Remove(VaultFormat.Key);
            var env = new PwGroup(true, true, "env", PwIcon.Folder);
            var shop = new PwGroup(true, true, "shop", PwIcon.Folder);
            var entry = new PwEntry(true, true);
            database.RootGroup.AddGroup(env, true);
            env.AddGroup(shop, true);
            shop.AddEntry(entry, true);
            entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
            entry.Strings.Set("BLOCKED", new ProtectedString(true, "x"));
            entry.Strings.Set("OTHER", new ProtectedString(true, "y"));
            entry.AddTag("env:shop");
            home = entry.Uuid.ToHexString().ToLowerInvariant();
        });
        EarlierRules rules = new([], [new(_agent.Name!, Run: null)], [new(_agent.Name!, home, "BLOCKED", AccessRule.Block)]);
        var text = new RuledType(FieldType.Text);

        using var vault = ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
        VaultUpgrade.ConvertInMemory(vault);
        var identity = VaultIdentity.Of(_directory, path);
        var items = vault.ReadAccessPlaces().Items;
        string Own(string field) => items.Single(item => item.Subjects.Contains(RequestSubject.OfField(field))).Id;
        Assert.DoesNotContain(home, new[] { Own("BLOCKED"), Own("OTHER") });
        (string Item, RequestSubject Field)[] fields = [(Own("BLOCKED"), "BLOCKED"), (Own("OTHER"), "OTHER")];
        var converted = LinkedAccess.Read(vault, identity, AccessConversion.Convert(rules, AccessMaps.Known(vault, Id, identity), items).Reading());

        Assert.Equal([AccessRule.Block, AccessRule.Ask], fields.Select(field => converted.Request(_agent, AccessActions.Read, field.Item, field.Field, text)!.Decide(default).Answer));
        Assert.Empty(converted.Attention);
    }

    /// <summary>A variable whose item was in Trash at the upgrade is still blocked once it is back, under its own item or, where the home item was, under that.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatWasSetForAVariableInTrash_HoldsOnceItIsBack(bool isOwnItem)
    {
        var home = new string('b', 32);
        var item = isOwnItem ? SplitVariable.IdOf(Guid.ParseExact(home, "N"), "KEY").ToString("N") : home;
        EarlierRules rules = new([], [new(_agent.Name!, Run: null)], [new(_agent.Name!, home, "KEY", AccessRule.Block)]);
        var converted = AccessConversion.Convert(rules, AccessMaps.Known("v"), []);
        var back = AccessMaps.Of("v", [], [new MappedItem(item, new EntryName("services", "KEY"), [], []) { Subjects = ["KEY"] }]);
        Assert.Equal(AccessRule.Block, back.Follow(converted).Request(_agent, AccessActions.Read, item, "KEY", _secret)!.Decide(default).Answer);
    }

    private VaultIdentity Identity => VaultIdentity.Of(_directory, _vault.Path);

    private static string Id => "vault";

    private AccessPlace Shop => PlaceOf("shop");

    private AccessPlace PlaceOf(string project, string? stage = null) => AccessMaps.PlaceIn(_vault, Id, project, stage);

    /// <summary>The vault as another app leaves a copy of it, opened again.</summary>
    private Vault Elsewhere(Action<PwDatabase> edit)
    {
        _vault.Save();
        var path = Path.Combine(_directory, "elsewhere.kdbx");
        File.Copy(_vault.Path, path);
        ForeignEdit.InFile(path, EnvStoreTests.MasterPassword, edit);
        return ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
    }

    private static PwEntry Entry(PwDatabase database, string title) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == title);

    private static EntryName Home(string project, string stage = "dev") => ProjectVariables.Home(project, stage);

    private static AccessSentence Never(AccessPlace place) => new("never", Who.AllAgents, AccessActions.Read, place, null, AccessRule.Block);

    private static AccessSentence Yes(AccessPlace place) => new("yes", _agent, AccessActions.Read, place, null, AccessRule.Allow);

    private AccessSentences Written(params AccessSentence[] written) => AccessMaps.Over([AccessMaps.Known(_vault, Id, Identity)], written).Shown();

    private LinkedAccess Follow(AccessSentences sentences) => LinkedAccess.Read(_vault, Identity, sentences);

    private AccessRule Decide(LinkedAccess access, EntryName item, KeyStage? asked = null) => Asking(access, IdOf(item), asked).Decide(default).Answer;

    private static AccessRequest Asking(LinkedAccess access, string item, KeyStage? asked = null) => access.Request(_agent, AccessActions.Read, item, "API_KEY", _secret, asked)!;

    private string IdOf(EntryName item) =>
        _vault.EntryUuid(item) ?? throw new InvalidOperationException($"{item} is not in the vault");

    private Sight Sees(LinkedAccess access, EntryName item) => Asking(access, IdOf(item)).Sees(default).Sight;

    private string FolderOf(EntryName item) => _vault.ReadAccessPlaces().Items.Single(held => string.Equals(held.Id, IdOf(item), StringComparison.OrdinalIgnoreCase)).Folders[^1];

    private void RestoreAll()
    {
        foreach (var recycled in _vault.ReadRecycled())
        {
            Assert.Equal(RestoreOutcome.Restored, _vault.RestoreRecycled(recycled.Id));
        }
    }

    private void Rename(string project, string renamed, Vault? vault = null)
    {
        var rename = ProjectRename.Preview(vault ?? _vault, project, renamed);
        Assert.True(rename.TryApply(vault ?? _vault, out var problem), problem);
    }

    private static void AddTagged(string title, string tag, Vault vault)
    {
        vault.AddEntry(new VaultEntry { GroupPath = "services", Title = title, Password = "x" });
        Assert.True(vault.AddTag(new EntryName("services", title), tag));
    }

    /// <summary>Moves each item of a project to Trash by itself, which leaves the project's record as it is.</summary>
    private void Empty(string project)
    {
        foreach (var item in ItemsOf(project, _vault))
        {
            Assert.Equal(DeletionOutcome.Recycled, _vault.RemoveEntry(item.Name!));
        }
    }

    private static List<MappedItem> ItemsOf(string project, Vault vault) =>
        [.. vault.ReadAccessPlaces().Items.Where(item => item.Tags.Any(tag => ProjectTag.Read(tag).Project == project))];

    /// <summary>Makes every record one keypaste can't read, as an app that dropped its fields would leave it.</summary>
    private void ForgetRecords()
    {
        foreach (var record in ProjectRecords.Read(_vault))
        {
            _vault.WriteProjectRecord(record.Entry, record.Name, new Dictionary<string, string> { [ProjectRecordText.IdField] = string.Empty });
        }
    }
}
