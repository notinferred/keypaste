using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Single cases, each with the answer the access design gives.</summary>
[Trait("Level", "Integration")]
public sealed class AccessCaseTests : IDisposable
{
    private static readonly Who _agent = Who.Agent("claude-code");
    private static readonly Who _all = Who.AllAgents;
    private const string _key = "v1";
    private const string _a = "0000000000000000000000000000000a";
    private const string _b = "0000000000000000000000000000000b";
    private const string _c = "0000000000000000000000000000000c";
    private const AccessActions _readUse = AccessActions.Read | AccessActions.Use;
    private static readonly RuledType _secret = new(FieldType.Secret);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-access-case-").FullName;
    private readonly Vault _vault;

    public AccessCaseTests() => _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData(null, true, false)]
    [InlineData(null, false, true)]
    [InlineData(null, true, true)]
    [InlineData("prod", false, false)]
    [InlineData("prod", true, false)]
    [InlineData("prod", false, true)]
    [InlineData("prod", true, true)]
    public void SharedItem_AfterItsProjectIsDeletedAndMadeAgain(string? stage, bool followed, bool madeAgain)
    {
        var stripe = Shared("Stripe", "env:shop:prod");
        ProjectVariables.Set(_vault, "shop", "prod", "OTHER", "x");
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Real(Written(Says("never", _all, AccessRule.Block, Real("shop", stage)), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere))).Sentences;
        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);

        if (followed)
        {
            kept = Real(kept).Sentences;
        }

        if (madeAgain)
        {
            ProjectVariables.Set(_vault, "shop", "NEW", "x");
        }

        Assert.Equal(AccessRule.Block, Real(kept, stripe));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SharedItem_WhenAnotherItemOfTheDeletedProjectIsRestored(bool followed)
    {
        var stripe = Shared("Stripe", "env:shop");
        ProjectVariables.Set(_vault, "shop", "OTHER", "x");
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Real(Written(Says("never", _all, AccessRule.Block, Real("shop")), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere))).Sentences;
        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);

        if (followed)
        {
            kept = Real(kept).Sentences;
        }

        foreach (var recycled in _vault.ReadRecycled())
        {
            _vault.RestoreRecycled(recycled.Id);
        }

        Assert.Equal(AccessRule.Block, Real(kept, stripe));
    }

    /// <summary>An answer for a new project replaces only answers about that project.</summary>
    [Fact]
    public void AnAnswerForANewProject_LeavesTheRenamedOnesAnswer()
    {
        ProjectVariables.Set(_vault, "shop", "KEY", "x");
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Real(Written(Says("wide", _all, AccessRule.Allow, AccessPlace.Everywhere), Says("never", _all, AccessRule.Block, Real("shop")))).Sentences;
        Assert.True(ProjectRename.Preview(_vault, "shop", "store").TryApply(_vault, out var problem), problem);
        ProjectVariables.Set(_vault, "shop", "KEY", "y");
        ProjectRecords.Ensure(_vault, "shop");
        kept = Real(kept).Sentences;
        Assert.Equal(AccessRule.Block, Real(kept, ProjectVariables.Home("store", "dev")));

        kept = Real(kept).With(Says("new", _all, AccessRule.Allow, Real("shop")));
        Assert.Equal(AccessRule.Block, Real(kept, ProjectVariables.Home("store", "dev")));
    }

    [Fact]
    public void AnAnswerForAProjectMadeAgain_LeavesTheDeletedOnesAnswer()
    {
        var stripe = Shared("Stripe", "env:shop");
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Real(Written(Says("wide", _all, AccessRule.Allow, AccessPlace.Everywhere), Says("never", _all, AccessRule.Block, Real("shop")))).Sentences;
        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);
        kept = Real(kept).Sentences;
        ProjectVariables.Set(_vault, "shop", "NEW", "x");
        kept = Real(kept).Sentences;
        Assert.Equal(AccessRule.Block, Real(kept, stripe));

        kept = Real(Real(kept).With(Says("new", _all, AccessRule.Allow, Real("shop")))).Sentences;
        Assert.Equal(AccessRule.Block, Real(kept, stripe));
    }

    /// <summary>"May see: never" refuses every action, so one whose place can't be found leaves no yes, as an access never does.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANeverNotFound_LeavesNoYes(bool aboutSeeing)
    {
        var written = Written(Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere));
        var map = Map([], Item(_a, "env:other"));
        written = aboutSeeing ? map.Follow(written).With(new SightSentence("never", _all, Shop, Sight.Never)) : map.Follow(written).With(Says("never", _all, AccessRule.Block, Shop));
        Assert.Equal(AccessRule.Ask, Decide(map, written, _a));
    }

    /// <summary>A folder's never and the item that was in it, once the folder is gone.</summary>
    [Fact]
    public void AFoldersNever_WhenTheFolderIsGoneAndItsItemIsBack()
    {
        var item = new EntryName("Bank", "login");
        _vault.AddEntry(new VaultEntry { GroupPath = "Bank", Title = "login", Password = "x" });
        var folder = AccessMap.Read(_vault, Id).Find(_vault.EntryUuid(item)!)[0].Folders[0];
        var kept = Real(Written(Says("never", _all, AccessRule.Block, new AccessPlace { Vault = Id, Folder = folder }), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere))).Sentences;
        Assert.Equal(AccessRule.Block, Real(kept, item));
        Assert.Equal(DeletionOutcome.Recycled, _vault.RemoveEntry(item));
        Assert.Equal(GroupOutcome.Deleted, _vault.DeleteGroup("Bank"));
        kept = Real(kept).Sentences;
        _vault.RestoreRecycled(Assert.Single(_vault.ReadRecycled()).Id);
        var back = Assert.Single(_vault.ReadAccessPlaces().Items);
        var decided = Real(kept).Request(_agent, AccessActions.Read, back.Id, "password", _secret)!.Decide(default).Answer;
        Assert.NotEqual(AccessRule.Allow, decided);
    }

    /// <summary>A never by name when two projects had the name before: neither can be told, so no yes.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFormerNameOfTwoProjects_LeavesNoYes(bool isExpected)
    {
        var map = Map([Record("p1", "store") with { Formerly = ["shop"] }, Record("p2", "market") with { Formerly = ["shop"] }], Item(_a, "env:store"), Item(_b, "env:market"));
        var written = Written(Says("never", _all, AccessRule.Block, ByName("shop", isExpected: isExpected)), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere));
        Assert.NotEqual(AccessRule.Allow, Decide(map, written, _a));
    }

    /// <summary>Two records with one ID and two names.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARecordCopiedUnderAnotherName_KeepsTheNever(bool copyFirst)
    {
        var kept = Map([Record("p", "shop")], Item(_a, "env:shop")).Follow(Written(Says("never", _all, AccessRule.Block, Shop), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere))).Sentences;
        ProjectRecord[] records = [Record("p", "shop"), Record("p", "copy")];
        var after = Map(copyFirst ? [records[1], records[0]] : records, Item(_a, "env:shop"), Item(_b, "env:shop"), Item(_c, "env:copy"));
        Assert.Equal(AccessRule.Block, Decide(after, kept, _a));
        Assert.Equal(AccessRule.Block, Decide(after, kept, _b));
    }

    /// <summary>Two live items with one UUID, in different places: a never on either holds.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TwoItemsWithOneId_AreBothUnderANeverOnEither(bool neverFirst)
    {
        MappedItem[] items = [Item(_a, "env:shop"), Item(_a, "env:blog")];
        var map = Map([Record("p", "shop"), Record("q", "blog")], neverFirst ? items : [items[1], items[0]]);
        Assert.Equal(AccessRule.Block, Decide(map, Written(Says("never", _all, AccessRule.Block, Shop), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere)), _a));
    }

    /// <summary>An override about a field named like a file isn't about that file.</summary>
    [Fact]
    public void AFieldNamedLikeAFile_StaysUnderTheFilesNever()
    {
        var file = RequestSubject.OfAttachment("key.pem");
        var field = RequestSubject.OfField("attachment:key.pem");
        var access = Map([], Item(_a)).Follow(Written(Says("never", _all, AccessRule.Block, new AccessPlace { Vault = _key, Item = _a, Field = file }), Says("yes", _agent, AccessRule.Allow, new AccessPlace { Vault = _key, Item = _a, Field = field })));
        Assert.Equal(AccessRule.Block, access.Request(_agent, AccessActions.Read, _a, field, _secret)!.Decide(default).Answer);
    }

    /// <summary>A yes carried over by a name is for the vault it was in, whose project of that name it finds once.</summary>
    [Fact]
    public void AYesByName_InAnotherVault()
    {
        var kept = Map([Record("p", "shop")], Item(_a, "env:shop")).Follow(Written(Says("yes", _agent, AccessRule.Allow, ByName("shop")))).Sentences;
        var other = AccessMaps.Of("v2", [Record("q", "shop")], [Item(_b, "env:shop")]);
        Assert.Equal(AccessRule.Ask, other.Follow(kept).Request(_agent, AccessActions.Read, _b, "KEY", _secret)!.Decide(default).Answer);
    }

    /// <summary>What a set answer refuses for a field whose recorded kind differs from the kind it has now.</summary>
    [Fact]
    public void Conversion_KeepsARefusalByTheRecordedKind()
    {
        var rules = AgentRules.Defaults
            .Setting(new TypeRule(_secret, null, ThisVault: false, null, AccessRule.Ask), AccessRule.Block, confirmed: true)
            .Confirming(new ConfirmedType(_a, "KEY", FieldType.Secret));
        Assert.Equal(AccessRule.Block, rules.Decide(_agent.Name, _a, "KEY", FieldType.Text, []).Rule);
        Assert.Equal(AccessRule.Block, Converted(rules, FieldType.Text, null));
    }

    [Fact]
    public void Conversion_KeepsARefusalWhereRecordsAreFull()
    {
        var rules = AgentRules.Defaults.Setting(new TypeRule(_secret, null, ThisVault: false, null, AccessRule.Ask), AccessRule.Block, confirmed: true).WithRecordsFull();
        Assert.Equal(AccessRule.Block, rules.Decide(_agent.Name, _a, "KEY", FieldType.Text, []).Rule);
        Assert.Equal(AccessRule.Block, Converted(rules, FieldType.Text, null));
    }

    /// <summary>Asked for in another of its projects, a shared item goes by that one.</summary>
    [Theory]
    [InlineData(null, AccessRule.Block)]
    [InlineData("shop", AccessRule.Block)]
    [InlineData("blog", AccessRule.Ask)]
    public void Conversion_KeepsAProjectsRefusalForASharedItem(string? asked, AccessRule expected)
    {
        var rules = AgentRules.Defaults.Setting(new TypeRule(null, null, ThisVault: false, "shop", AccessRule.Ask), AccessRule.Block, confirmed: true);
        Assert.Equal(AccessRule.Block, rules.Decide(_agent.Name, _a, "KEY", FieldType.Secret, ["shop", "blog"]).Rule);
        Assert.Equal(expected, Converted(rules, FieldType.Secret, asked is null ? null : new KeyStage(asked, "dev"), "env:shop", "env:blog"));
    }

    /// <summary>A deleted project's items come back from Trash with their tags; its yes has ended.</summary>
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(true, "prod")]
    [InlineData(false, "prod")]
    public void AYes_AfterItsProjectIsDeletedAndRestored(bool followed, string? stage)
    {
        ProjectVariables.Set(_vault, "shop", "prod", "KEY", "x");
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Real(Written(Says("yes", _agent, AccessRule.Allow, Real("shop", stage)))).Sentences;
        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);

        if (followed)
        {
            kept = Real(kept).Sentences;
        }

        foreach (var recycled in _vault.ReadRecycled())
        {
            _vault.RestoreRecycled(recycled.Id);
        }

        Assert.Equal(AccessRule.Ask, Real(kept, ProjectVariables.Home("shop", "prod")));
    }

    /// <summary>A stage is removed and another takes its name, by the app's own edits; one key was in both.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStagesYes_WhenAnotherStageTakesItsName(bool followed)
    {
        var both = Shared("Stripe", "env:shop:staging");
        Assert.True(_vault.AddTag(both, "env:shop:prod"));
        var other = Shared("Live", "env:shop:prod");
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Real(Written(Says("yes", _agent, AccessRule.Allow, Real("shop", "staging")))).Sentences;
        Assert.True(StageRemoval.Preview(_vault, "shop", "staging").TryApply(_vault, out var problem), problem);

        if (followed)
        {
            kept = Real(kept).Sentences;
        }

        Assert.True(StageRename.Preview(_vault, "shop", "prod", "staging").TryApply(_vault, out problem), problem);
        Assert.Equal(AccessRule.Ask, Real(kept, other));
    }

    /// <summary>The same with a yes for a stage that has no key yet.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEmptyStagesYes_WhenAnotherStageTakesItsName(bool followed)
    {
        var first = Shared("Stripe", "env:shop:staging");
        var other = Shared("Live", "env:shop:prod");
        Assert.True(_vault.RemoveTags(first, ["env:shop:staging"]));
        var kept = Real(Written(Says("yes", _agent, AccessRule.Allow, Real("shop", "staging")))).Sentences;

        if (followed)
        {
            kept = Real(kept).Sentences;
        }

        Assert.True(StageRename.Preview(_vault, "shop", "prod", "staging").TryApply(_vault, out var problem), problem);
        Assert.Equal(AccessRule.Ask, Real(kept, other));
        Assert.Equal([new AccessAttention("yes", PlaceState.Ended)], Real(kept).Attention);
    }

    /// <summary>An item added to a place after it was last read, which then goes with its project.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("prod")]
    public void AnItemAddedSinceTheLastRead_StaysUnderItsDeletedProjectsNever(string? stage)
    {
        ProjectVariables.Set(_vault, "shop", "prod", "KEY", "x");
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Real(Written(Says("never", _all, AccessRule.Block, Real("shop", stage)), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere))).Sentences;
        var later = Shared("Stripe", "env:shop:prod");
        ProjectRecords.Ensure(_vault, "shop");
        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);
        Assert.Equal(AccessRule.Block, Real(kept, later));
    }

    /// <summary>Two copies of a vault each made a project of one name: a yes stays with its own, a refusal of either holds for both, until they are joined.</summary>
    [Fact]
    public void TwoProjectsMadeApartUnderOneName_AreBothUnderEachOnesNever_UntilJoined()
    {
        MappedItem InP(string id) => Item(id, "env:shop") with { Held = new IdentifiedItem(id, ["env:shop"], new ItemIdentity(id, 1, [new ItemLink("p", "p-dev", "env:shop", LinkState.Member)])) };
        MappedItem InQ(string id) => Item(id, "env:shop") with { Held = new IdentifiedItem(id, ["env:shop"], new ItemIdentity(id, 1, [new ItemLink("q", "q-dev", "env:shop", LinkState.Member)])) };
        var (p, q) = (Record("p", "shop"), Record("q", "shop"));
        var inQ = Shop with { Project = "q" };
        var apart = Map([p, q], InP(_a), InQ(_b));
        var joined = Map([p, q with { Same = [new ProjectAlias("q", "p"), new ProjectAlias("q-dev", "p-dev")] }], InP(_a), InQ(_b));

        var yes = Written(Says("yes", _agent, AccessRule.Allow, Shop));
        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (Decide(apart, yes, _a), Decide(apart, yes, _b)));
        Assert.Equal((AccessRule.Allow, AccessRule.Allow), (Decide(joined, yes, _a), Decide(joined, yes, _b)));

        foreach (var answer in new[] { AccessRule.Ask, AccessRule.Block })
        {
            var refused = Written(Says("yes", _agent, AccessRule.Allow, Shop), Says("no", _agent, answer, inQ));
            Assert.Equal((answer, answer), (Decide(apart, refused, _a), Decide(apart, refused, _b)));
        }

        // Nothing says which of the two an item made now is for.
        AccessRule Made(AccessSentences sentences) => apart.Follow(sentences).RequestForNewItem(_agent, AccessActions.Read, "KEY", _secret, ["env:shop"], []).Decide(default).Answer;
        Assert.Equal(AccessRule.Ask, Made(Written(Says("yes", _agent, AccessRule.Allow, Shop), Says("other", _agent, AccessRule.Allow, inQ))));
        Assert.Equal(AccessRule.Block, Made(Written(Says("never", _all, AccessRule.Block, inQ))));
    }

    /// <summary>What a carried-over sentence named is found once; what isn't found asks, or for a yes is left out.</summary>
    [Fact]
    public void ASentenceCarriedOverByName_IsBoundToTheIdOnce_AndAsksUntilItIsFound()
    {
        var never = Says("never", _all, AccessRule.Block, ByName("shop"));
        var written = Written(never, Says("wide", _agent, AccessRule.Allow, AccessPlace.Everywhere), Says("yes", _agent, AccessRule.Allow, ByName("shop")));
        var before = Map([], Item(_a, "env:shop"), Item(_b, "env:blog")).Follow(written);
        AccessDecision Of(LinkedAccess access, string item) => access.Request(_agent, AccessActions.Read, item, "KEY", _secret)!.Decide(default);

        Assert.Equal([new AccessAttention("never", PlaceState.Unknown)], before.Attention);
        Assert.Equal(new AccessDecision(AccessRule.Block, "never"), Of(before, _a));
        Assert.Equal(new AccessDecision(AccessRule.Ask, "never"), Of(before, _b));
        Assert.DoesNotContain(before.Sentences.Access, sentence => sentence.Id == "yes");

        // Every vault has its own copy of a rule written for them all, so one that has no such project isn't asked about it.
        var unexpected = Map([], Item(_b, "env:blog")).Follow(Written(never with { Place = ByName("shop", isExpected: false) }, Says("wide", _agent, AccessRule.Allow, AccessPlace.Everywhere)));
        Assert.Empty(unexpected.Attention);
        Assert.Equal(AccessRule.Allow, Of(unexpected, _b).Answer);

        var bound = Map([Record("p", "shop"), Record("q", "blog")], Item(_a, "env:shop"), Item(_b, "env:blog")).Follow(before.Sentences);
        Assert.Equal("p", bound.Sentences.Access.Single(sentence => sentence.Id == "never").Place.Project);
        Assert.Empty(bound.Attention);
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Of(bound, _a).Answer, Of(bound, _b).Answer));

        // The name goes to another project, and the sentence doesn't.
        var renamed = Map([Record("p", "store"), Record("r", "shop")], Item(_a, "env:store"), Item(_b, "env:shop")).Follow(bound.Sentences);
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Of(renamed, _a).Answer, Of(renamed, _b).Answer));
        Assert.Equal(new ProjectNames("store", null), renamed.Sentences.Access.Single(sentence => sentence.Id == "never").Place.Names);

        // Two of the name can't be told apart, so it is for both.
        Assert.Equal(["p", "q"], Map([Record("p", "shop"), Record("q", "shop")]).Follow(Written(never)).Sentences.Access.Where(sentence => sentence.Place.Project is not null).Select(sentence => sentence.Place.Project));
    }

    /// <summary>Another app may have renamed the field, so one that wasn't there when the never was written asks.</summary>
    [Fact]
    public void AFieldsNever_AsksAboutAFieldTheItemDidNotHave()
    {
        MappedItem Holding(params RequestSubject[] subjects) => Item(_a) with { Subjects = subjects };
        AccessDecision Of(LinkedAccess access, RequestSubject field) => access.Request(_agent, AccessActions.Read, _a, field, _secret)!.Decide(default);
        var file = RequestSubject.OfAttachment("key.pem");
        var written = Written(Says("never", _all, AccessRule.Block, new AccessPlace { Vault = _key, Item = _a, Field = "KEY" }), Says("wide", _agent, AccessRule.Allow, AccessPlace.Everywhere));
        var kept = Map([], Holding("KEY", "OTHER", file)).Follow(written).Sentences;
        var later = Map([], Holding("RENAMED", "OTHER", file)).Follow(kept);

        Assert.Equal((AccessRule.Block, AccessRule.Allow, AccessRule.Allow), (Of(later, "KEY").Answer, Of(later, "OTHER").Answer, Of(later, file).Answer));
        Assert.Equal(new AccessDecision(AccessRule.Ask, "never"), Of(later, "RENAMED"));
        Assert.Equal(AccessRule.Allow, Of(later, "password").Answer);

        // Asked about it by name, the person settled that it is another.
        var settled = Map([], Holding("RENAMED", "OTHER", file)).Follow(later.With(Says("yes", _agent, AccessRule.Allow, new AccessPlace { Vault = _key, Item = _a, Field = "RENAMED" })));
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Of(settled, "KEY").Answer, Of(settled, "RENAMED").Answer));

        // Gone before the never was first read, it may be any of them.
        Assert.Equal(AccessRule.Ask, Of(Map([], Holding("RENAMED", "OTHER")).Follow(written), "OTHER").Answer);
    }

    /// <summary>A stage the person counts as production is that stage under any name.</summary>
    [Fact]
    public void AStageCountedAsProduction_StaysSoWhenRenamed()
    {
        var written = Written(Says("never", _all, AccessRule.Block, new AccessPlace { Stages = StageKind.Production }), Says("wide", _agent, AccessRule.Allow, AccessPlace.Everywhere)) with { ProductionStages = ["s1"] };

        Assert.Equal(AccessRule.Block, Decide(Map([Record("p", "shop", ("s1", "live"))], Item(_a, "env:shop:live")), written, _a));
        Assert.Equal(AccessRule.Block, Decide(Map([Record("p", "shop", ("s1", "eu"), ("s2", "live"))], Item(_a, "env:shop:eu")), written, _a));
        Assert.Equal(AccessRule.Allow, Decide(Map([Record("p", "shop", ("s1", "eu"), ("s2", "live"))], Item(_a, "env:shop:live")), written, _a));
    }

    private string Id => VaultIdentity.Of(_directory, _vault.Path).Key;

    private static AccessRule Converted(AgentRules rules, FieldType type, KeyStage? asked, params string[] tags)
    {
        var map = Map([Record("p", "shop"), Record("q", "blog")], Item(_a, tags));
        return map.Follow(AccessConversion.Convert(rules, _key, [new FieldKind(_a, "KEY", new RuledType(type))])).Request(_agent, AccessActions.Read, _a, "KEY", new RuledType(type), asked)!.Decide(default).Answer;
    }

    private AccessPlace Real(string project, string? stage = null) => AccessMaps.PlaceIn(_vault, Id, project, stage);

    private static AccessPlace Shop => new() { Vault = _key, Project = "p" };

    private static AccessPlace ByName(string project, string? stage = null, bool isExpected = true) => new() { Vault = _key, Names = new ProjectNames(project, stage) { IsExpected = isExpected } };

    private static AccessSentence Says(string id, Who who, AccessRule answer, AccessPlace place) => new(id, who, _readUse, place, null, answer);

    private static AccessSentences Written(params AccessSentence[] written) => AccessSentences.Defaults with { Access = [.. AccessSentences.Defaults.Access, .. written] };

    private static MappedItem Item(string id, params string[] tags) => new(id, new EntryName("services", id), tags, []);

    private static ProjectRecord Record(string id, string name, params (string Id, string Name)[] stages) => new(id, name, [new ProjectStageId($"{id}-dev", "dev"), .. stages.Select(stage => new ProjectStageId(stage.Id, stage.Name))], []);

    private static AccessMap Map(IReadOnlyList<ProjectRecord> records, params MappedItem[] items) => AccessMaps.Of(_key, records, items);

    private static AccessRule Decide(AccessMap map, AccessSentences sentences, string item) =>
        map.Follow(sentences).Request(_agent, AccessActions.Read, item, "KEY", _secret)!.Decide(default).Answer;

    private LinkedAccess Real(AccessSentences sentences) => LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, _vault.Path), sentences);

    private AccessRule Real(AccessSentences sentences, EntryName item) =>
        Real(sentences).Request(_agent, AccessActions.Read, _vault.EntryUuid(item)!, "KEY", _secret)!.Decide(default).Answer;

    private EntryName Shared(string title, string tag)
    {
        var name = new EntryName("services", title);
        _vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = title });
        Assert.True(_vault.SetFields(name, [new FieldWrite("KEY", "x")]));
        Assert.True(_vault.AddTag(name, tag));
        return name;
    }
}
