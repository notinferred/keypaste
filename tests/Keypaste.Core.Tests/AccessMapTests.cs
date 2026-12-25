using KeePassLib;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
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
            [ProjectRecords.IdField] = "second23",
            [ProjectRecords.NameField] = "shop",
            [ProjectRecords.StagesField] = """[{"id":"stage234","name":"prod"}]""",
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

        // So does one about what may be seen, which would have refused every action.
        var unseen = Follow(Written(Yes(AccessPlace.Everywhere)) with { Seen = [.. AccessSentences.Defaults.Seen, new SightSentence("unseen", Who.AllAgents, lost.Place, Sight.Never)] });
        Assert.Equal(new AccessDecision(AccessRule.Ask, "unseen"), Asking(unseen, IdOf(_login)).Decide(default));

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
        var kept = Follow(Written(Yes(place), Yes(PlaceOf(project, "prod")) with { Id = "yes-prod" }) with { Seen = [.. AccessSentences.Defaults.Seen, new SightSentence("seen", _agent, place, Sight.Shown)] }).Sentences;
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

    /// <summary>One of the two names is no project's once the copies are merged, so what is under it is asked about.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AProjectRenamedDifferentlyInTwoCopies_GivesNoYesUnderEither(bool wasFollowedBetween)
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
        Assert.All(items, item => Assert.NotEqual(AccessRule.Allow, Asking(now, item.Id).Decide(default).Answer));
    }

    /// <summary>A pattern that names a project keeps to that project, whoever has the name later.</summary>
    [Theory]
    [InlineData("tag:env:shop")]
    [InlineData("tag:env:shop:prod")]
    [InlineData("tag:env:shop:p*")]
    public void APatternThatNamesAProject_FollowsItsRename_AndNeverPassesToAnother(string pattern)
    {
        ProjectRecords.Ensure(_vault, "shop");
        var written = AccessSentences.Defaults with { Seen = AccessConversion.Seen(_agent.Name!, [pattern], Id, isReached: true) };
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFoldersNever_StaysOnItsItemsWhenTheFolderIsGone(bool wasFollowedBetween)
    {
        var sentences = Follow(Written(Never(new AccessPlace { Vault = Id, Folder = FolderOf(_login) }), Yes(AccessPlace.Everywhere))).Sentences;
        Assert.Equal(DeletionOutcome.Recycled, _vault.RemoveEntry(_login, out var recycled));
        Assert.Equal(GroupOutcome.Deleted, _vault.DeleteGroup("Work"));

        if (wasFollowedBetween)
        {
            sentences = Follow(sentences).Sentences;
        }

        Assert.NotEqual(RestoreOutcome.NothingMatched, _vault.RestoreRecycled(recycled));
        var restored = Assert.Single(_vault.ReadAccessPlaces().Items, held => held.Name!.Title == _login.Title);
        var now = Follow(sentences);

        Assert.Equal(AccessRule.Block, Asking(now, restored.Id).Decide(default).Answer);
        Assert.Equal(AccessRule.Allow, Decide(now, Home("blog")));
        Assert.Equal([new AccessAttention("never", PlaceState.Held)], now.Attention);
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
        Assert.Equal([Id], unsaid.MayBeCopyOf);
        Assert.False(unsaid.HasChanged);
        Assert.Equal((AccessRule.Ask, AccessRule.Block, AccessRule.Ask), Answers(unsaid));

        var moved = LinkedAccess.Read(opened, there, unsaid.Moved(Id));
        Assert.Empty(moved.MayBeCopyOf);
        Assert.Equal((AccessRule.Allow, AccessRule.Block, AccessRule.Allow), Answers(moved));
        Assert.Equal([there.Key], Follow(moved.Sentences).MayBeCopyOf);

        var copied = LinkedAccess.Read(opened, there, unsaid.Copied());
        Assert.Empty(copied.MayBeCopyOf);
        Assert.Equal(AccessRule.Block, Answers(copied).Prod);
        Assert.Equal((AccessRule.Allow, "wide"), (Answers(copied).Dev, Asking(copied, IdOf(Home("shop"))).Decide(default).By));
        Assert.Equal((AccessRule.Allow, AccessRule.Block, AccessRule.Allow), Answers(Follow(copied.Sentences)));

        // A yes for the vault it was copied from is not for the copy.
        var pinned = LinkedAccess.Read(opened, there, unsaid.Copied() with { Access = [.. unsaid.Copied().Access.Where(sentence => sentence.Id != "wide")] });
        Assert.Equal((AccessRule.Ask, AccessRule.Block, AccessRule.Ask), Answers(pinned));

        using var another = ClaimedVault.Create(Path.Combine(_directory, "another.kdbx"), EnvStoreTests.MasterPassword);
        Assert.Empty(LinkedAccess.Read(another, VaultIdentity.Of(_directory, another.Path), kept).MayBeCopyOf);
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

    private VaultIdentity Identity => VaultIdentity.Of(_directory, _vault.Path);

    private string Id => Identity.Key;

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

    private static AccessSentences Written(params AccessSentence[] written) => AccessSentences.Defaults with { Access = [.. AccessSentences.Defaults.Access, .. written] };

    private LinkedAccess Follow(AccessSentences sentences) => LinkedAccess.Read(_vault, Identity, sentences);

    private AccessRule Decide(LinkedAccess access, EntryName item, KeyStage? asked = null) => Asking(access, IdOf(item), asked).Decide(default).Answer;

    private static AccessRequest Asking(LinkedAccess access, string item, KeyStage? asked = null) => access.Request(_agent, AccessActions.Read, item, "API_KEY", _secret, asked)!;

    private string IdOf(EntryName item) =>
        _vault.EntryUuid(item) ?? throw new InvalidOperationException($"{item} is not in the vault");

    private Sight Sees(LinkedAccess access, EntryName item) => Asking(access, IdOf(item)).Sees(default).Sight;

    private string FolderOf(EntryName item) => _vault.ReadAccessPlaces().Items.Single(held => string.Equals(held.Id, IdOf(item), StringComparison.OrdinalIgnoreCase)).Folders[^1];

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
            _vault.WriteProjectRecord(record.Entry, record.Name, new Dictionary<string, string> { [ProjectRecords.IdField] = string.Empty });
        }
    }
}
