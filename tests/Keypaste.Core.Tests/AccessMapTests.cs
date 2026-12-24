using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a sentence names is found by its ID in a real vault, through a rename, a move, a second record, a lost one and a project made again.</summary>
[Trait("Level", "Integration")]
public sealed class AccessMapTests : IDisposable
{
    private static readonly Who _agent = Who.Agent("claude-code");
    private const string _needsStoredIds = "an item's tag holds only the name; its project's and stage's ID has to be stored with it";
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
    public void ARenamedProject_KeepsItsYesOnlyWhereItsRecordSaysItIsTheSame()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Yes(Shop), Yes(new AccessPlace { Vault = Id, Project = "blog" }) with { Id = "blog" })).Sentences;
        Rename("shop", "store");
        Rename("blog", "news");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Allow, Decide(now, Home("store", "prod")));
        Assert.Equal(AccessRule.Ask, Decide(now, Home("news")));
        Assert.Equal([new AccessAttention("blog", PlaceState.Ended)], now.Attention);
    }

    /// <summary>A project renamed to the name of an empty one takes over nothing that was said of that one.</summary>
    [Fact]
    public void AnEmptyProjectsYes_DoesNotPassToOneThatTakesItsName()
    {
        ProjectRecords.EnsurePlace(_vault, "new", null);
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Yes(Shop with { Project = "new" }))).Sentences;
        Rename("shop", "new");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Ask, Decide(now, Home("new")));
        Assert.Equal([new AccessAttention("yes", PlaceState.Ended)], now.Attention);
    }

    [Fact]
    public void ARenamedStage_KeepsItsSentences()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Never(Shop with { Stage = "prod" }), Yes(Shop))).Sentences;
        var rename = StageRename.Preview(_vault, "shop", "prod", "live");
        Assert.True(rename.TryApply(_vault, out var problem), problem);
        ProjectVariables.Set(_vault, "shop", "live", "LATER", "x");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Block, Decide(now, Home("shop", "prod")));
        Assert.Equal(AccessRule.Block, Decide(now, Home("shop", "live")));
        Assert.Equal(AccessRule.Allow, Decide(now, Home("shop")));
        Assert.Empty(now.Attention);
    }

    /// <summary>A tag changed in another app leaves the record's stage as it was, so only the item says the never is about it.</summary>
    [Fact(Skip = _needsStoredIds)]
    public void AStageRetaggedElsewhere_KeepsItsNeverOnItsItems_AndNeverFollowsThemIntoDev()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var item = Home("shop", "prod");
        Assert.True(_vault.AddTag(item, "env:shop"));
        var kept = Follow(Written(Never(Shop with { Stage = "prod" }), Yes(Shop))).Sentences;
        Assert.True(_vault.RemoveTags(item, ["env:shop:prod"]));
        Assert.True(_vault.AddTag(item, "env:shop:live"));
        ProjectRecords.Ensure(_vault, "shop");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Block, Decide(now, item, new KeyStage("shop", "live")));
        Assert.Equal(AccessRule.Allow, Decide(now, item, new KeyStage("shop", "dev")));
        Assert.Equal([new AccessAttention("never", PlaceState.Held)], now.Attention);
    }

    /// <summary>Two copies that each made a record before they synced give one project two IDs, and either names it.</summary>
    [Fact]
    public void ASecondRecordOfOneProject_IsTheSameProject()
    {
        ProjectRecords.Ensure(_vault, "shop");
        _vault.WriteProjectRecord(null, "shop", new Dictionary<string, string>
        {
            [ProjectRecords.IdField] = "second23",
            [ProjectRecords.NameField] = "shop",
            [ProjectRecords.StagesField] = """[{"id":"stage234","name":"prod"}]""",
        });

        Assert.Equal(2, ProjectRecords.Read(_vault).Count);
        var never = Never(Shop with { Stage = "prod" }) with { Links = [new PlaceLink(Id, "shop", "prod") { ProjectId = "second23", StageId = "stage234" }] };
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
        var lost = Never(new AccessPlace { Vault = Id, Project = "gone" }) with { Links = [new PlaceLink(Id, "gone", null) { ProjectId = "nothere2" }] };
        var now = Follow(Written(lost, Yes(AccessPlace.Everywhere)));

        Assert.Equal(new AccessDecision(AccessRule.Ask, "never"), Asking(now, IdOf(Home("blog"))).Decide(default));
        Assert.Equal([new AccessAttention("never", PlaceState.Unknown)], now.Attention);

        // So does one about what may be seen, which would have refused every action.
        var unseen = Follow(Written(Yes(AccessPlace.Everywhere)) with { Seen = [.. AccessSentences.Defaults.Seen, new SightSentence("unseen", Who.AllAgents, lost.Place, Sight.Never) { Links = lost.Links }] });
        Assert.Equal(new AccessDecision(AccessRule.Ask, "unseen"), Asking(unseen, IdOf(_login)).Decide(default));

        // The same loss leaves a yes covering nothing.
        Assert.Equal(AccessRule.Ask, Decide(Follow(Written(Yes(lost.Place) with { Links = lost.Links })), Home("blog")));
    }

    /// <summary>A project made again under a name is another one, so neither a yes nor a never about the first is about it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProjectMadeAgain_InheritsNothing(bool wasSeenGone)
    {
        ProjectRecords.Ensure(_vault, "shop");
        AddTagged("shared", "env:shop", _vault);
        var yes = Follow(Written(Yes(Shop), Yes(Shop with { Stage = "prod" }) with { Id = "yes-prod" })).Sentences;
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
        var place = Shop with { Project = project };
        ProjectRecords.EnsurePlace(_vault, project, "prod");
        var kept = Follow(Written(Yes(place), Yes(place with { Stage = "prod" }) with { Id = "yes-prod" }) with { Seen = [.. AccessSentences.Defaults.Seen, new SightSentence("seen", _agent, place, Sight.Shown)] }).Sentences;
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
        var kept = Follow(Written(Yes(new AccessPlace { Vault = Id, Project = "blog", Stage = "staging" }))).Sentences;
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
        var kept = Follow(Written(Yes(Shop with { Project = "blog" }))).Sentences;
        ForgetRecords();
        ProjectRecords.Ensure(_vault, "blog");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Ask, Decide(now, Home("blog")));
        Assert.Equal([new AccessAttention("yes", PlaceState.Ended)], now.Attention);
    }

    [Fact]
    public void DeletingAProject_MarksEveryRecordOfIt_AndKeepsItsIds()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var before = ProjectRecords.Find(_vault, "shop")!;
        Assert.Null(before.Life);

        Assert.True(ProjectRecords.Retire(_vault, "shop"));
        var once = ProjectRecords.Find(_vault, "shop")!;
        ProjectRecords.Ensure(_vault, "shop");
        Rename("shop", "store");
        var kept = ProjectRecords.Find(_vault, "store")!;
        Assert.True(ProjectRecords.Retire(_vault, "store"));

        Assert.NotNull(once.Life);
        Assert.Equal((before.Id, once.Life), (kept.Id, kept.Life));
        Assert.NotEqual(once.Life, ProjectRecords.Find(_vault, "store")!.Life);
        Assert.False(ProjectRecords.Retire(_vault, "blog"));

        // Nothing is in it and nothing records it, so there is nothing to delete.
        Assert.False(ProjectDeletion.Preview(_vault, "never-made").ChangesVault);
        Assert.False(ProjectDeletion.Preview(_vault, "never-made").TryApply(_vault, out _));
    }

    [Fact]
    public void FollowingAgain_ChangesNothingUntilTheVaultDoes()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var folder = new AccessPlace { Vault = Id, Folder = FolderOf(_login) };
        var written = Written(Never(Shop), Yes(Shop with { Stage = "prod" }), Never(folder) with { Id = "folder" }) with { Seen = [new SightSentence("seen", _agent, Shop, Sight.Shown)] };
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

    /// <summary>An item in Trash keeps the tag it had, so restoring it brings back a name that is no project's now.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnItemRestoredUnderAFormerName_IsAskedAbout(bool wasFollowedBetween)
    {
        var (kept, item) = RestoredAfterRename(wasFollowedBetween, isNameTaken: false);
        var now = Follow(kept);

        Assert.Equal(new AccessDecision(AccessRule.Ask, "never"), Asking(now, item).Decide(default));
        Assert.Equal(AccessRule.Block, Decide(now, Home("store")));
    }

    [Theory(Skip = _needsStoredIds)]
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
        var map = AccessMap.Read(merged);
        var now = map.Follow(kept);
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

    /// <summary>A vault is known by what is in it, so its sentences go on when its file is moved.</summary>
    [Fact]
    public void AMovedVaultFile_KeepsItsSentences()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Never(Shop), Yes(AccessPlace.Everywhere))).Sentences;
        _vault.Save();
        var moved = Path.Combine(_directory, "moved.kdbx");
        File.Copy(_vault.Path, moved);
        using var opened = ClaimedVault.Open(moved, EnvStoreTests.MasterPassword);
        var now = AccessMap.Read(opened).Follow(kept);

        Assert.Equal(AccessRule.Block, Asking(now, IdOf(Home("shop"))).Decide(default).Answer);
        using var another = ClaimedVault.Create(Path.Combine(_directory, "another.kdbx"), EnvStoreTests.MasterPassword);
        Assert.NotEqual(Id, AccessMap.Read(another).Vault);
    }

    [Fact]
    public void AProjectWithNoId_GetsNoYes_AndANeverMakesTheAnswerAsk()
    {
        var first = Follow(Written(Never(Shop with { Stage = "prod" }), Yes(Shop), Yes(AccessPlace.Everywhere) with { Id = "wide" }));
        Assert.Equal([new AccessAttention("never", PlaceState.Unknown), new AccessAttention("yes", PlaceState.Ended)], first.Attention);
        Assert.Equal(new AccessDecision(AccessRule.Ask, "never"), Asking(first, IdOf(Home("shop", "prod"))).Decide(default));

        ProjectRecords.Ensure(_vault, "shop");
        var linked = Follow(first.Sentences);
        var link = Assert.Single(linked.Sentences.Access.Single(sentence => sentence.Id == "never").Links);
        var record = ProjectRecords.Find(_vault, "shop")!;

        Assert.Equal((record.Id, record.Stages.Single(stage => stage.Name == "prod").Id), (link.ProjectId, link.StageId));
        Assert.Equal([new AccessAttention("yes", PlaceState.Ended)], linked.Attention);
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Decide(linked, Home("shop", "prod")), Decide(linked, Home("shop"))));

        // The never is about a project, so an item whose own project has no ID may be in it.
        Assert.Equal(AccessRule.Ask, Decide(linked, Home("blog")));
        Assert.Equal(AccessRule.Allow, Decide(linked, _login));
    }

    /// <summary>A never can be about a name in every vault, and is then followed in each; a yes says which vault's project it is about.</summary>
    [Fact]
    public void ANeverForEveryVault_IsFollowedInEach_AndAYesForNoneCoversNothing()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var place = new AccessPlace { Project = "shop" };
        var other = new AccessMap("v2", [new ProjectRecord("othervlt", "shop", [new ProjectStageId("otherdev", "dev")], [])], [new MappedItem("0f", new EntryName("env/shop", "x"), ["env:shop"], [])], new HashSet<string>());
        var kept = other.Follow(Follow(Written(Never(place), Yes(AccessPlace.Everywhere))).Sentences).Sentences;
        Rename("shop", "store");
        kept = Follow(kept).Sentences;

        Assert.Equal(AccessRule.Block, Decide(Follow(kept), Home("store")));
        Assert.Equal("store", Follow(kept).PlaceOf("never")!.Project);
        Assert.Equal(AccessRule.Block, Asking(other.Follow(kept), "0f").Decide(default).Answer);
        Assert.Empty(new AccessMap("v3", [], [], new HashSet<string>()).Follow(kept).Attention);

        // Answered under the new name, the old one is left where the project still has it.
        var answered = Follow(kept).With(Never(new AccessPlace { Project = "store" }) with { Id = "ask", Answer = AccessRule.Ask });
        Assert.Equal(AccessRule.Allow, Decide(Follow(answered), Home("store")));
        Assert.Equal(AccessRule.Block, Asking(other.Follow(answered), "0f").Decide(default).Answer);

        // Answered under the old one, it is left on the project that has another now.
        answered = Follow(kept).With(Never(place) with { Id = "ask", Answer = AccessRule.Ask });
        Assert.Equal(AccessRule.Block, Decide(Follow(answered), Home("store")));
        Assert.Equal(AccessRule.Allow, Asking(other.Follow(answered), "0f").Decide(default).Answer);

        var yes = Follow(Written(Yes(place with { Project = "store" })));
        Assert.Equal(AccessRule.Ask, Decide(yes, Home("store")));
        Assert.Equal([new AccessAttention("yes", PlaceState.Missing)], yes.Attention);
    }

    /// <summary>A stage whose key was moved out by the person isn't gone, so nothing is said of it and its never doesn't follow the key.</summary>
    [Fact]
    public void AnItemTakenOutOfAStage_LeavesItsNever_AndNothingIsReported()
    {
        AddTagged("shared", "env:shop:prod", _vault);
        var shared = new EntryName("services", "shared");
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Never(Shop with { Stage = "prod" }), Yes(AccessPlace.Everywhere))).Sentences;
        Assert.True(StageRemoval.Preview(_vault, "shop", "prod").TryApply(_vault, out var problem), problem);
        var now = Follow(kept);

        Assert.Equal(AccessRule.Allow, Decide(now, shared));
        Assert.Empty(now.Attention);
    }

    [Fact]
    public void ASentenceAboutOneVault_IsKeptAsItIsInAnother_AndReplacedByItsNewName()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Never(Shop), Yes(AccessPlace.Everywhere))).Sentences;
        var other = new AccessMap("v2", [new ProjectRecord("othervlt", "shop", [new ProjectStageId("otherdev", "dev")], [])], [new MappedItem("0f", new EntryName("env/shop", "x"), ["env:shop"], [])], new HashSet<string>()).Follow(kept);

        Assert.False(other.HasChanged);
        Assert.Empty(other.Attention);
        Assert.Equal(AccessRule.Allow, Asking(other, "0f").Decide(default).Answer);

        Rename("shop", "store");
        var renamed = Follow(kept).With(Never(Shop with { Project = "store" }) with { Id = "ask", Answer = AccessRule.Ask });
        Assert.DoesNotContain(renamed.Access, sentence => sentence.Id == "never");
    }

    private string Id => LinkedAccess.Read(_vault, AccessSentences.Defaults).Vault;

    private AccessPlace Shop => new() { Vault = Id, Project = "shop" };

    private static EntryName Home(string project, string stage = "dev") => ProjectVariables.Home(project, stage);

    private static AccessSentence Never(AccessPlace place) => new("never", Who.AllAgents, AccessActions.Read, place, null, AccessRule.Block);

    private static AccessSentence Yes(AccessPlace place) => new("yes", _agent, AccessActions.Read, place, null, AccessRule.Allow);

    private static AccessSentences Written(params AccessSentence[] written) => AccessSentences.Defaults with { Access = [.. AccessSentences.Defaults.Access, .. written] };

    private LinkedAccess Follow(AccessSentences sentences) => LinkedAccess.Read(_vault, sentences);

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
