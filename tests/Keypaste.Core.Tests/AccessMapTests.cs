using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a sentence names is found by its ID in a real vault, through a rename, a move, a second record, a lost one and a project made again.</summary>
[Trait("Level", "Integration")]
public sealed class AccessMapTests : IDisposable
{
    private const string _agent = "claude-code";
    private const string _key = "v1";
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARenamedProject_KeepsItsSentences_LinkedOrNot(bool hasRecord)
    {
        if (hasRecord)
        {
            ProjectRecords.Ensure(_vault, "shop");
        }

        var kept = Follow(Written(Never(Shop), Yes(AccessPlace.Everywhere))).Sentences;
        Rename("shop", "store");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Block, Decide(now, Home("store")));
        Assert.Equal(AccessRule.Block, Decide(now, Home("store", "prod")));
        Assert.Equal(AccessRule.Allow, Decide(now, Home("blog")));
        Assert.Equal(hasRecord ? PlaceState.Linked : PlaceState.Held, now.StateOf("never"));

        if (hasRecord)
        {
            ProjectVariables.Set(_vault, "store", "staging", "LATER", "x");
            Assert.Equal(AccessRule.Block, Decide(Follow(now.Sentences), Home("store", "staging")));
        }
    }

    [Fact]
    public void ARenamedProject_KeepsItsYesOnlyWhereItsRecordSaysItIsTheSame()
    {
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Follow(Written(Yes(Shop), Yes(new AccessPlace { Vault = _key, Project = "blog" }) with { Id = "blog" })).Sentences;
        Rename("shop", "store");
        Rename("blog", "news");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Allow, Decide(now, Home("store", "prod")));
        Assert.Equal(AccessRule.Ask, Decide(now, Home("news")));
        Assert.Equal([new AccessAttention("blog", PlaceState.Ended)], now.Attention);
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
    [Fact]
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
        var first = ProjectRecords.Find(_vault, "shop")!;
        _vault.WriteProjectRecord(null, "shop", new Dictionary<string, string>
        {
            [ProjectRecords.IdField] = "second23",
            [ProjectRecords.NameField] = "shop",
            [ProjectRecords.StagesField] = """[{"id":"stage234","name":"prod"}]""",
        });

        Assert.Equal(2, ProjectRecords.Read(_vault).Count);
        Assert.Equal("prod", ProjectRecords.FindStageById(_vault, first.Id, "stage234")?.Name);
        Assert.Equal(ProjectRecords.FindStageById(_vault, first.Id, "stage234"), ProjectRecords.FindStageById(_vault, "second23", first.Stages.Single(stage => stage.Name == "prod").Id));
        Assert.Null(ProjectRecords.FindStageById(_vault, first.Id, "nothere2"));

        var never = Never(Shop with { Stage = "prod" }) with { Links = [new PlaceLink(_key, "shop", "prod") { ProjectId = "second23", StageId = "stage234" }] };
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
        var lost = Never(new AccessPlace { Vault = _key, Project = "gone" }) with { Links = [new PlaceLink(_key, "gone", null) { ProjectId = "nothere2" }] };
        var now = Follow(Written(lost, Yes(AccessPlace.Everywhere)));

        Assert.Equal(new AccessDecision(AccessRule.Ask, "never"), now.Decide(Asking(Home("blog"))));
        Assert.Equal([new AccessAttention("never", PlaceState.Unknown)], now.Attention);

        // The same loss leaves a yes covering nothing.
        Assert.Equal(AccessRule.Ask, Decide(Follow(Written(Yes(lost.Place) with { Links = lost.Links })), Home("blog")));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AProjectMadeAgain_InheritsNoYesAndKeepsItsNever(bool hasRecord, bool wasSeenGone)
    {
        if (hasRecord)
        {
            ProjectRecords.Ensure(_vault, "shop");
        }

        var id = ProjectRecords.Find(_vault, "shop")?.Id;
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

        // The record outlives the project, so the ID alone says it is the same one.
        Assert.Equal(hasRecord, ProjectRecords.Find(_vault, "shop")!.Id == id);

        var now = Follow(yes);
        Assert.Equal(AccessRule.Ask, Decide(now, Home("shop")));
        Assert.Equal(AccessRule.Ask, Decide(now, Home("shop", "prod")));
        Assert.Equal([new AccessAttention("yes", PlaceState.Ended), new AccessAttention("yes-prod", PlaceState.Ended)], now.Attention);
        Assert.Equal(AccessRule.Ask, Decide(Follow(now.Sentences), Home("shop")));
        Assert.Equal(AccessRule.Block, Decide(Follow(never), Home("shop")));
        Assert.Equal(AccessRule.Block, Decide(Follow(never), Home("shop", "prod")));

        // Written again, the yes is for the new project.
        Assert.Equal(AccessRule.Allow, Decide(Follow(now.Sentences.With(Yes(Shop) with { Id = "again" })), Home("shop")));
    }

    /// <summary>Deleting a project no item is in changes nothing in the vault, so a yes can't wait to be told.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEmptyProjectMadeAgain_InheritsNoYes(bool hadItems)
    {
        ProjectRecords.Ensure(_vault, "shop");

        if (!hadItems)
        {
            Empty("shop");
        }

        var kept = Follow(Written(Yes(Shop), Yes(Shop with { Stage = "prod" }) with { Id = "yes-prod" })).Sentences;

        if (hadItems)
        {
            Empty("shop");
        }

        ProjectVariables.Set(_vault, "shop", "prod", "API_KEY", "another");
        var now = Follow(kept);

        Assert.Equal(AccessRule.Ask, Decide(now, Home("shop", "prod")));
        Assert.Equal([new AccessAttention("yes", PlaceState.Ended), new AccessAttention("yes-prod", PlaceState.Ended)], now.Attention);
    }

    /// <summary>A stage with no key yet has no item of its own to be known by, so its project's items say whether it is the same one.</summary>
    [Fact]
    public void AYesForAStageWithNoKeyYet_CoversItsFirst_ButNotInAProjectMadeAgain()
    {
        ProjectRecords.Ensure(_vault, "blog");
        var kept = Follow(Written(Yes(new AccessPlace { Vault = _key, Project = "blog", Stage = "staging" }))).Sentences;
        ProjectVariables.Set(_vault, "blog", "staging", "API_KEY", "first");
        Assert.Equal(AccessRule.Allow, Decide(Follow(kept), Home("blog", "staging")));

        Empty("blog");
        ProjectVariables.Set(_vault, "blog", "API_KEY", "another");
        ProjectVariables.Set(_vault, "blog", "staging", "API_KEY", "another");
        Assert.Equal(AccessRule.Ask, Decide(Follow(kept), Home("blog", "staging")));
    }

    /// <summary>An item in Trash keeps the tag it had, so restoring it brings the project's former name back.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AnItemRestoredUnderAFormerName_IsStillUnderTheNever(bool wasFollowedBetween, bool isNameTaken)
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
        var now = Follow(kept);

        Assert.Equal(AccessRule.Block, now.Decide(Asking(item)).Answer);
        Assert.Equal(AccessRule.Block, now.Decide(Asking(item, new KeyStage("shop", "prod"))).Answer);
        Assert.Equal(AccessRule.Block, Decide(now, Home("store")));
        Assert.Equal(AccessRule.Allow, Decide(now, Home("blog")));
        Assert.Equal([new AccessAttention("never", PlaceState.Held)], now.Attention);

        if (isNameTaken)
        {
            Assert.Equal(AccessRule.Allow, Decide(now, Home("shop")));
        }
    }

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
        var map = AccessMap.Read(merged, _key);
        var now = map.Follow(kept);
        List<string> projects = ["shop", "store", "market"];
        List<MappedItem> items = [.. projects.SelectMany(project => ItemsOf(project, merged)).Distinct()];

        Assert.NotEmpty(ItemsOf("store", merged));
        Assert.NotEmpty(ItemsOf("market", merged));
        Assert.All(items, item => Assert.Equal(AccessRule.Block, now.Decide(map.Request(_agent, AccessActions.Read, item.Id, "API_KEY", new RuledType(FieldType.Secret))!).Answer));
    }

    /// <summary>A pattern that names a project keeps to that project, whoever has the name later.</summary>
    [Theory]
    [InlineData("tag:env:shop")]
    [InlineData("tag:env:shop:prod")]
    [InlineData("tag:env:shop:p*")]
    public void APatternThatNamesAProject_FollowsItsRename_AndNeverPassesToAnother(string pattern)
    {
        ProjectRecords.Ensure(_vault, "shop");
        var written = AccessSentences.Defaults with { Seen = AccessConversion.Seen(_agent, [pattern], [_key]) };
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
        var never = Written(Never(Shop), Yes(AccessPlace.Everywhere));
        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);

        Assert.Equal(AccessRule.Block, Decide(Follow(never), stripe));
        Assert.Equal(AccessRule.Allow, Decide(Follow(never), _login));
    }

    [Fact]
    public void ARenamedOrMovedFolder_KeepsItsSentences_AndADeletedOneCoversNothing()
    {
        var folder = AccessMap.Read(_vault, _key).Request(_agent, AccessActions.Read, IdOf(_login), "password", new RuledType(FieldType.Secret))!.Folders[^1];
        var place = new AccessPlace { Vault = _key, Folder = folder };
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
        Assert.Null(AccessMap.Read(_vault, _key).Request(_agent, AccessActions.Read, item, "password", new RuledType(FieldType.Secret)));
    }

    [Fact]
    public void ASentenceWithNoRecordToGoBy_GoesByTheNameUntilThereIsOne()
    {
        var first = Follow(Written(Yes(Shop with { Stage = "prod" })));
        Assert.Equal(PlaceState.NotLinked, first.StateOf("yes"));
        Assert.Equal(AccessRule.Allow, Decide(first, Home("shop", "prod")));

        ProjectRecords.Ensure(_vault, "shop");
        var linked = Follow(first.Sentences);
        var link = Assert.Single(linked.Sentences.Access.Single(sentence => sentence.Id == "yes").Links);
        var record = ProjectRecords.Find(_vault, "shop")!;

        Assert.Equal(PlaceState.Linked, linked.StateOf("yes"));
        Assert.Equal((record.Id, record.Stages.Single(stage => stage.Name == "prod").Id), (link.ProjectId, link.StageId));
    }

    [Fact]
    public void ASentenceAboutANameInEveryVault_IsFollowedInEachApart()
    {
        var named = Written(Never(new AccessPlace { Project = "shop" }), Yes(AccessPlace.Everywhere));
        ProjectRecords.Ensure(_vault, "shop");
        var other = new AccessMap("v2", [], [new MappedItem("0f", new EntryName("env/shop", "x"), ["env:shop"], [])], new HashSet<string>());
        var kept = other.Follow(Follow(named).Sentences).Sentences;
        Rename("shop", "store");

        Assert.Equal(AccessRule.Block, Decide(Follow(kept), Home("store")));
        Assert.Equal(AccessRule.Block, other.Follow(kept).Decide(other.Request(_agent, AccessActions.Read, "0f", "API_KEY", new RuledType(FieldType.Secret))!).Answer);

        // A vault that has no such project has nothing to look at.
        Assert.Empty(new AccessMap("v3", [], [], new HashSet<string>()).Follow(kept).Attention);
    }

    private static AccessPlace Shop => new() { Vault = _key, Project = "shop" };

    private static EntryName Home(string project, string stage = "dev") => ProjectVariables.Home(project, stage);

    private static AccessSentence Never(AccessPlace place) => new("never", null, AccessActions.Read, place, null, AccessRule.Block);

    private static AccessSentence Yes(AccessPlace place) => new("yes", _agent, AccessActions.Read, place, null, AccessRule.Allow);

    private static AccessSentences Written(params AccessSentence[] written) => AccessSentences.Defaults with { Access = [.. AccessSentences.Defaults.Access, .. written] };

    private LinkedAccess Follow(AccessSentences sentences) => AccessMap.Read(_vault, _key).Follow(sentences);

    private AccessRule Decide(LinkedAccess access, EntryName item, KeyStage? asked = null) => access.Decide(Asking(item, asked)).Answer;

    private AccessRequest Asking(EntryName item, KeyStage? asked = null) => Asking(IdOf(item), asked);

    private AccessRequest Asking(string item, KeyStage? asked = null) =>
        AccessMap.Read(_vault, _key).Request(_agent, AccessActions.Read, item, "API_KEY", new RuledType(FieldType.Secret), asked)!;

    private string IdOf(EntryName item) =>
        _vault.EntryUuid(item) ?? throw new InvalidOperationException($"{item} is not in the vault");

    private Sight Sees(LinkedAccess access, EntryName item) => access.Sees(Asking(item)).Sight;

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
            Assert.Equal(DeletionOutcome.Recycled, _vault.RemoveEntry(item.Name));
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
