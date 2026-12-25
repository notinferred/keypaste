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
        var folder = AccessMap.Read(_vault, Identity).Find(_vault.EntryUuid(item)!)[0].Folders[0];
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
        var wide = Written(Says("wide", _agent, AccessRule.Allow, AccessPlace.Everywhere));
        var never = Says("never", _all, AccessRule.Block, new AccessPlace { Vault = _key, Item = _a, Field = "KEY" });
        var kept = Map([], Holding("KEY", "OTHER", file)).Follow(wide).With(never);
        var later = Map([], Holding("RENAMED", "OTHER", file)).Follow(kept);
        Assert.Empty(Map([], Holding("KEY", "OTHER", file)).Follow(kept).Attention);
        Assert.Equal([new AccessAttention("never", PlaceState.FieldGone)], later.Attention);

        Assert.Equal((AccessRule.Block, AccessRule.Allow, AccessRule.Allow), (Of(later, "KEY").Answer, Of(later, "OTHER").Answer, Of(later, file).Answer));
        Assert.Equal(new AccessDecision(AccessRule.Ask, "never"), Of(later, "RENAMED"));
        Assert.Equal(AccessRule.Allow, Of(later, "password").Answer);

        // Asked about it by name, the person settled that it is another.
        var settled = Map([], Holding("RENAMED", "OTHER", file)).Follow(later.With(Says("yes", _agent, AccessRule.Allow, new AccessPlace { Vault = _key, Item = _a, Field = "RENAMED" })));
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Of(settled, "KEY").Answer, Of(settled, "RENAMED").Answer));

        // Gone before the never was said, it may be any of them.
        var gone = Map([], Holding("RENAMED", "OTHER"));
        Assert.Equal(AccessRule.Ask, Of(gone.Follow(gone.Follow(wide).With(never)), "OTHER").Answer);
    }

    /// <summary>Naming one field settles that field for whom it was said, while it holds, and says nothing of it to a wider yes.</summary>
    [Theory]
    [InlineData(AccessRule.Allow)]
    [InlineData(AccessRule.Ask)]
    public void AnAnswerOnAnotherField_ChangesNoNever(AccessRule answer)
    {
        var codex = Who.Agent("codex");
        var place = new AccessPlace { Vault = _key, Item = _a, Field = "KEY" };
        var before = Map([], Item(_a) with { Subjects = ["KEY"] }).Follow(Written(Says("wide", _agent, AccessRule.Allow, AccessPlace.Everywhere), Says("wide2", codex, AccessRule.Allow, AccessPlace.Everywhere)));
        var map = Map([], Item(_a) with { Subjects = ["KEY", "NEW"] });
        var kept = before.With(Says("never", _all, AccessRule.Block, place));
        AccessRule Of(Who who, AccessSentences sentences, int hours) => map.Follow(sentences).Request(who, AccessActions.Read, _a, "NEW", _secret)!.Decide(DateTimeOffset.UnixEpoch.AddHours(hours)).Answer;
        Assert.Equal((AccessRule.Ask, AccessRule.Ask), (Of(_agent, kept, 0), Of(codex, kept, 0)));

        kept = map.Follow(kept).With(Says("own", _agent, answer, place with { Field = "NEW" }) with { End = AccessEnd.At(DateTimeOffset.UnixEpoch.AddHours(1)) });
        Assert.Equal((answer, AccessRule.Ask), (Of(_agent, kept, 0), Of(codex, kept, 0)));
        Assert.Equal((AccessRule.Ask, AccessRule.Ask), (Of(_agent, kept, 2), Of(codex, kept, 2)));
    }

    /// <summary>A yes for an item whose tag and link disagree counts beside a wider one, whichever has the lower ID.</summary>
    [Theory]
    [InlineData("a", "z")]
    [InlineData("z", "a")]
    public void AYesForADoubtedItem_CountsWhateverItsIdIs(string own, string wide)
    {
        var doubted = Item(_a, "env:shop") with { Held = new IdentifiedItem(_a, ["env:shop"], new ItemIdentity(_a, 1, [new ItemLink("q", "q-dev", "env:blog", LinkState.Member)])) };
        var written = Written(Says(wide, _agent, AccessRule.Allow, AccessPlace.Everywhere) with { Actions = AccessActions.Read }, Says(own, _agent, AccessRule.Allow, new AccessPlace { Vault = _key, Item = _a }));
        Assert.Equal(AccessRule.Allow, Decide(Map([Record("p", "shop"), Record("q", "blog")], doubted), written, _a));
    }

    /// <summary>A field judged as the kind it was goes on so once another app renames it: a field that turns up in its place asks.</summary>
    [Fact]
    public void AKeptKindWhoseFieldIsGone_HasTheItemsOtherFieldsAsk()
    {
        MappedItem Holding(params RequestSubject[] subjects) => Item(_a) with { Subjects = subjects };
        AccessRule Of(AccessSentences sentences, RequestSubject field, params RequestSubject[] subjects) =>
            Map([], Holding(subjects)).Follow(sentences).Request(_agent, AccessActions.Read, _a, field, new RuledType(FieldType.Text))!.Decide(default).Answer;
        var kept = Written(Says("never", _all, AccessRule.Block, AccessPlace.Everywhere) with { Kind = _secret }, Says("wide", _agent, AccessRule.Allow, AccessPlace.Everywhere)) with { KeptKinds = [new FieldKind(_a, "KEY", _secret)] };

        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Of(kept, "KEY", "KEY", "OTHER"), Of(kept, "OTHER", "KEY", "OTHER")));
        Assert.Equal((AccessRule.Ask, AccessRule.Allow), (Of(kept, "RENAMED", "RENAMED", "OTHER"), Of(kept, "username", "RENAMED", "OTHER")));

        var named = kept with { Access = [.. kept.Access, Says("named", _agent, AccessRule.Allow, new AccessPlace { Vault = _key, Item = _a, Field = "RENAMED" })] };
        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (Of(named, "RENAMED", "RENAMED", "OTHER"), Of(named, "OTHER", "RENAMED", "OTHER")));

        // One that says its kind settles it as well.
        named = named with { Access = [.. named.Access.Select(sentence => sentence.Id == "named" ? sentence with { Kind = new RuledType(FieldType.Text) } : sentence)] };
        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (Of(named, "RENAMED", "RENAMED", "OTHER"), Of(named, "OTHER", "RENAMED", "OTHER")));
    }

    /// <summary>A name read in a file that only has the vault's path is another project's, so the sentence isn't bound to it.</summary>
    [Fact]
    public void ANeverCarriedOverByName_IsBoundToNothingInAnotherVaultsFile()
    {
        var written = Written(Says("never", _all, AccessRule.Block, ByName("shop"))) with { Vaults = [AccessMaps.Known(_key) with { Key = "v2" }] };
        var read = AccessMaps.Of("v2", [Record("q", "shop")], [Item(_b, "env:shop")]).Follow(written);

        Assert.Equal(AccessRule.Block, read.Request(_agent, AccessActions.Read, _b, "KEY", _secret)!.Decide(default).Answer);
        Assert.False(read.HasChanged);
        Assert.Same(written, read.Sentences);
    }

    /// <summary>A sentence for a vault that isn't among those known can't be told to be another's, so a never leaves no yes.</summary>
    [Fact]
    public void ANeverForAVaultNobodyKnows_LeavesNoYes()
    {
        var written = Written(Says("never", _all, AccessRule.Block, new AccessPlace { Vault = "lost", Item = _b }), Says("wide", _agent, AccessRule.Allow, AccessPlace.Everywhere));
        Assert.Equal(AccessRule.Ask, Decide(Map([], Item(_a)), written, _a));
    }

    /// <summary>A stage that ever has a production name is production, under every name after and before, until the person takes it out, which no name undoes.</summary>
    [Theory]
    [InlineData("prod", "live")]
    [InlineData("live", "prod")]
    [InlineData("live", "prod-eu", "live")]
    [InlineData("live", "main")]
    public void AStageEverNamedProduction_StaysProduction_UntilThePersonTakesItOut(params string[] names)
    {
        AccessMap Under(string name) => Map([Record("p", "shop", ("s1", name))], Item(_a, $"env:shop:{name}"));
        var kept = Written(
            Says("never", _all, AccessRule.Block, new AccessPlace { Stages = StageKind.Production }),
            Says("dev", _agent, AccessRule.Allow, new AccessPlace { Stages = StageKind.Development }));
        var isProduction = false;

        foreach (var name in names)
        {
            isProduction |= name.StartsWith("prod", StringComparison.Ordinal);
            Assert.Equal(isProduction ? AccessRule.Block : AccessRule.Allow, Decide(Under(name), kept, _a));
            var read = Under(name).Follow(kept);
            Assert.Equal(isProduction, read.IsProduction("s1"));
            kept = read.Sentences;
            Assert.False(Under(name).Follow(kept).HasChanged);
        }

        var last = Under(names[^1]).Follow(kept);
        kept = last.WithProduction("s1", isProduction: false);
        Assert.All(names, name => Assert.Equal(isProduction || !name.StartsWith("prod", StringComparison.Ordinal) ? AccessRule.Allow : AccessRule.Block, Decide(Under(name), kept, _a)));

        // Never production, it isn't taken out, so the name still counts.
        Assert.Equal(isProduction ? AccessRule.Allow : AccessRule.Block, Decide(Under("production"), kept, _a));

        kept = Under("live").Follow(kept).WithProduction("s1", isProduction: true);
        Assert.Equal(AccessRule.Block, Decide(Under("live"), kept, _a));
    }

    /// <summary>One stage of two joined keeps being production if either was.</summary>
    [Fact]
    public void TwoStagesJoined_AreProductionIfEitherWas()
    {
        var written = Written(Says("never", _all, AccessRule.Block, new AccessPlace { Stages = StageKind.Production }), Says("wide", _agent, AccessRule.Allow, AccessPlace.Everywhere));
        var kept = Map([Record("p", "shop", ("s1", "live"), ("s2", "prod"))]).Follow(written).Sentences;
        var joined = Map([Record("p", "shop", ("s1", "live")), Record("p", "shop", ("s2", "live")) with { Same = [new ProjectAlias("s2", "s1")] }], Item(_a, "env:shop:live"));
        Assert.Equal(AccessRule.Block, Decide(joined, kept, _a));
        Assert.Equal(AccessRule.Allow, Decide(joined, joined.Follow(kept).WithProduction("s2", isProduction: false), _a));
    }

    /// <summary>Production is stricter only where the person made it so: a yes for every stage, project or thing in sight covers it, whatever is kept of the stage.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWideYes_CoversProduction(bool isKeptAsProduction)
    {
        var map = Map([Record("p", "shop", ("s1", "prod"))], Item(_a, "env:shop:prod"));

        foreach (var place in new AccessPlace[] { AccessPlace.Everywhere, new() { Stages = StageKind.Any }, new() { InSight = true }, Shop, Shop with { Stage = "s1" } })
        {
            var written = Written(Says("yes", _agent, AccessRule.Allow, place));
            Assert.Equal(AccessRule.Allow, Decide(map, isKeptAsProduction ? map.Follow(written).WithProduction("s1", isProduction: true) : written, _a));
        }
    }

    /// <summary>What a deleted folder's sentence did where another was as close: the item's own answer and a never go on deciding.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatStaysOnAFoldersItems_LoosensNothing(bool isNever)
    {
        var folder = new string('f', 32);
        AccessMap In(params string[] folders) => AccessMaps.Of(_key, [Record("p", "shop")], [Item(_a, "env:shop") with { Folders = folders }, Item(_b) with { Folders = folders }], folders);
        var answer = isNever ? AccessRule.Block : AccessRule.Ask;
        var place = new AccessPlace { Vault = _key, Folder = folder };
        var written = Written(
            Says("folder", _agent, answer, place),
            Says("project", _all, isNever ? AccessRule.Ask : AccessRule.Block, Shop),
            Says("item", _agent, AccessRule.Allow, new AccessPlace { Vault = _key, Item = _b }),
            Says("wide", _agent, AccessRule.Allow, AccessPlace.Everywhere));
        var read = In(folder).Follow(written);
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Decide(In(folder), written, _a), Decide(In(folder), written, _b)));
        Assert.Equal(["folder"], read.HeldByFolder(folder));

        var kept = read.WithoutFolder(folder, staysOnItems: true);
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Decide(In(), kept, _a), Decide(In(), kept, _b)));
        Assert.Empty(In().Follow(kept).Attention);
    }

    /// <summary>A vault is told to the person by its path, which no text about it repeats.</summary>
    [Fact]
    public void AVaultsPath_IsForThePersonOnly()
    {
        var open = AccessMaps.Of("v2", [], [Item(_a)]).Follow(Written() with { Vaults = [AccessMaps.Known(_key) with { Key = "v2" }] });
        var known = Assert.Single(open.MayBe);
        Assert.Equal("path of v1", known.Path);
        Assert.DoesNotContain(known.Path, $"{known} {open.Sentences} {open.Request(_agent, AccessActions.Read, _a, "KEY", _secret)!.Decide(default)}", StringComparison.Ordinal);
        Assert.Equal(new KnownVault(_key, "v2", "root of v2", "path of v2"), Assert.Single(open.Moved(_key).Vaults));
    }

    /// <summary>A stage the person counts as production is that stage under any name.</summary>
    [Fact]
    public void AStageCountedAsProduction_StaysSoWhenRenamed()
    {
        var written = Written(Says("never", _all, AccessRule.Block, new AccessPlace { Stages = StageKind.Production }), Says("wide", _agent, AccessRule.Allow, AccessPlace.Everywhere)) with { Stages = [new KnownStage("s1", IsProduction: true)] };

        Assert.Equal(AccessRule.Block, Decide(Map([Record("p", "shop", ("s1", "live"))], Item(_a, "env:shop:live")), written, _a));
        Assert.Equal(AccessRule.Block, Decide(Map([Record("p", "shop", ("s1", "eu"), ("s2", "live"))], Item(_a, "env:shop:eu")), written, _a));
        Assert.Equal(AccessRule.Allow, Decide(Map([Record("p", "shop", ("s1", "eu"), ("s2", "live"))], Item(_a, "env:shop:live")), written, _a));
    }

    private static string Id => "real";

    private VaultIdentity Identity => VaultIdentity.Of(_directory, _vault.Path);

    private static AccessRule Converted(AgentRules rules, FieldType type, KeyStage? asked, params string[] tags)
    {
        var map = Map([Record("p", "shop"), Record("q", "blog")], Item(_a, tags));
        return map.Follow(AccessConversion.Convert(rules, AccessMaps.Known(_key), [new FieldKind(_a, "KEY", new RuledType(type))], [])).Request(_agent, AccessActions.Read, _a, "KEY", new RuledType(type), asked)!.Decide(default).Answer;
    }

    private AccessPlace Real(string project, string? stage = null) => AccessMaps.PlaceIn(_vault, Id, project, stage);

    private static AccessPlace Shop => new() { Vault = _key, Project = "p" };

    private static AccessPlace ByName(string project, string? stage = null, bool isExpected = true) => new() { Vault = _key, Names = new ProjectNames(project, stage) { IsExpected = isExpected } };

    private static AccessSentence Says(string id, Who who, AccessRule answer, AccessPlace place) => new(id, who, _readUse, place, null, answer);

    private AccessSentences Written(params AccessSentence[] written) => AccessMaps.Over([AccessMaps.Known(_key), AccessMaps.Known(_vault, Id, Identity)], written);

    private static MappedItem Item(string id, params string[] tags) => new(id, new EntryName("services", id), tags, []);

    private static ProjectRecord Record(string id, string name, params (string Id, string Name)[] stages) => new(id, name, [new ProjectStageId($"{id}-dev", "dev"), .. stages.Select(stage => new ProjectStageId(stage.Id, stage.Name))], []);

    private static AccessMap Map(IReadOnlyList<ProjectRecord> records, params MappedItem[] items) => AccessMaps.Of(_key, records, items);

    private static AccessRule Decide(AccessMap map, AccessSentences sentences, string item) =>
        map.Follow(sentences).Request(_agent, AccessActions.Read, item, "KEY", _secret)!.Decide(default).Answer;

    private LinkedAccess Real(AccessSentences sentences) => LinkedAccess.Read(_vault, Identity, sentences);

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
