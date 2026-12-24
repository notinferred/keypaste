using Keypaste.Core.Agents;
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
        var kept = Real(Written(Says("never", _all, AccessRule.Block, Shop(stage, Id)), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere))).Sentences;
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
        var kept = Real(Written(Says("never", _all, AccessRule.Block, Shop(null, Id)), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere))).Sentences;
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
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAnswerForANewProject_LeavesTheRenamedOnesAnswer(bool inOneVault)
    {
        ProjectVariables.Set(_vault, "shop", "KEY", "x");
        ProjectRecords.Ensure(_vault, "shop");
        var place = inOneVault ? Shop(null, Id) : new AccessPlace { Project = "shop" };
        var kept = Real(Written(Says("wide", _all, AccessRule.Allow, AccessPlace.Everywhere), Says("never", _all, AccessRule.Block, place))).Sentences;
        Assert.True(ProjectRename.Preview(_vault, "shop", "store").TryApply(_vault, out var problem), problem);
        ProjectVariables.Set(_vault, "shop", "KEY", "y");
        ProjectRecords.Ensure(_vault, "shop");
        kept = Real(kept).Sentences;
        Assert.Equal(AccessRule.Block, Real(kept, ProjectVariables.Home("store", "dev")));

        kept = Real(kept).With(Says("new", _all, AccessRule.Allow, place));
        Assert.Equal(AccessRule.Block, Real(kept, ProjectVariables.Home("store", "dev")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAnswerForAProjectMadeAgain_LeavesTheDeletedOnesAnswer(bool inOneVault)
    {
        var stripe = Shared("Stripe", "env:shop");
        ProjectRecords.Ensure(_vault, "shop");
        var place = inOneVault ? Shop(null, Id) : new AccessPlace { Project = "shop" };
        var kept = Real(Written(Says("wide", _all, AccessRule.Allow, AccessPlace.Everywhere), Says("never", _all, AccessRule.Block, place))).Sentences;
        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);
        kept = Real(kept).Sentences;
        ProjectVariables.Set(_vault, "shop", "NEW", "x");
        kept = Real(kept).Sentences;
        Assert.Equal(AccessRule.Block, Real(kept, stripe));

        kept = Real(Real(kept).With(Says("new", _all, AccessRule.Allow, place))).Sentences;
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
        written = aboutSeeing ? map.Follow(written).With(new SightSentence("never", _all, Shop(null), Sight.Never)) : map.Follow(written).With(Says("never", _all, AccessRule.Block, Shop(null)));
        Assert.Equal(AccessRule.Ask, Decide(map, written, _a));
    }

    /// <summary>A folder's never and the item that was in it, once the folder is gone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFoldersNever_WhenTheFolderIsGoneAndItsItemIsBack(bool inOneVault)
    {
        var item = new EntryName("Bank", "login");
        _vault.AddEntry(new VaultEntry { GroupPath = "Bank", Title = "login", Password = "x" });
        var folder = AccessMap.Read(_vault).Find(_vault.EntryUuid(item)!)[0].Folders[0];
        var kept = Real(Written(Says("never", _all, AccessRule.Block, new AccessPlace { Vault = inOneVault ? Id : null, Folder = folder }), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere))).Sentences;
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
    public void AFormerNameOfTwoProjects_LeavesNoYes(bool inOneVault)
    {
        var map = Map([Record("p1", "store") with { Formerly = ["shop"] }, Record("p2", "market") with { Formerly = ["shop"] }], Item(_a, "env:store"), Item(_b, "env:market"));
        var place = inOneVault ? Shop(null) : new AccessPlace { Project = "shop" };
        var written = Written(Says("never", _all, AccessRule.Block, place), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere));
        Assert.NotEqual(AccessRule.Allow, Decide(map, written, _a));
    }

    /// <summary>Two records with one ID and two names.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARecordCopiedUnderAnotherName_KeepsTheNever(bool copyFirst)
    {
        var kept = Map([Record("p", "shop")], Item(_a, "env:shop")).Follow(Written(Says("never", _all, AccessRule.Block, Shop(null)), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere))).Sentences;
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
        Assert.Equal(AccessRule.Block, Decide(map, Written(Says("never", _all, AccessRule.Block, Shop(null)), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere)), _a));
    }

    /// <summary>An override about a field named like a file isn't about that file.</summary>
    [Fact]
    public void AFieldNamedLikeAFile_StaysUnderTheFilesNever()
    {
        var file = RequestSubject.OfAttachment("key.pem");
        var field = RequestSubject.OfField("attachment:key.pem");
        var access = Map([], Item(_a)).Follow(Written(Says("never", _all, AccessRule.Block, new AccessPlace { Item = _a, Field = file }), Says("yes", _agent, AccessRule.Allow, new AccessPlace { Item = _a, Field = field })));
        Assert.Equal(AccessRule.Block, access.Request(_agent, AccessActions.Read, _a, field, _secret)!.Decide(default).Answer);
    }

    /// <summary>A yes with no vault was written while one vault was open.</summary>
    [Fact]
    public void AYesByName_InAnotherVault()
    {
        var kept = Map([Record("p", "shop")], Item(_a, "env:shop")).Follow(Written(Says("yes", _agent, AccessRule.Allow, new AccessPlace { Project = "shop" }))).Sentences;
        var other = new AccessMap("v2", [Record("q", "shop")], [Item(_b, "env:shop")], new HashSet<string>());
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
        var kept = Real(Written(Says("yes", _agent, AccessRule.Allow, Shop(stage, Id)))).Sentences;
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
        var kept = Real(Written(Says("yes", _agent, AccessRule.Allow, Shop("staging", Id)))).Sentences;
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
        ProjectRecords.Ensure(_vault, "shop");
        Assert.True(StageRemoval.Preview(_vault, "shop", "staging").TryApply(_vault, out var problem), problem);
        var kept = Real(Written(Says("yes", _agent, AccessRule.Allow, Shop("staging", Id)))).Sentences;

        if (followed)
        {
            kept = Real(kept).Sentences;
        }

        Assert.True(StageRename.Preview(_vault, "shop", "prod", "staging").TryApply(_vault, out problem), problem);
        Assert.Equal(AccessRule.Ask, Real(kept, other));
    }

    /// <summary>An item added to a place after it was last read, which then goes with its project.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("prod")]
    public void AnItemAddedSinceTheLastRead_StaysUnderItsDeletedProjectsNever(string? stage)
    {
        ProjectVariables.Set(_vault, "shop", "prod", "KEY", "x");
        ProjectRecords.Ensure(_vault, "shop");
        var kept = Real(Written(Says("never", _all, AccessRule.Block, Shop(stage, Id)), Says("yes", _agent, AccessRule.Allow, AccessPlace.Everywhere))).Sentences;
        var later = Shared("Stripe", "env:shop:prod");
        ProjectRecords.Ensure(_vault, "shop");
        Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out var problem), problem);
        Assert.Equal(AccessRule.Block, Real(kept, later));
    }

    private string Id => Real(AccessSentences.Defaults).Vault;

    private static AccessRule Converted(AgentRules rules, FieldType type, KeyStage? asked, params string[] tags)
    {
        var map = Map([Record("p", "shop"), Record("q", "blog")], Item(_a, tags));
        return map.Follow(AccessConversion.Convert(rules, _key, [new FieldKind(_a, "KEY", new RuledType(type))])).Request(_agent, AccessActions.Read, _a, "KEY", new RuledType(type), asked)!.Decide(default).Answer;
    }

    private static AccessPlace Shop(string? stage, string? vault = null) => new() { Vault = vault ?? _key, Project = "shop", Stage = stage };

    private static AccessSentence Says(string id, Who who, AccessRule answer, AccessPlace place) => new(id, who, _readUse, place, null, answer);

    private static AccessSentences Written(params AccessSentence[] written) => AccessSentences.Defaults with { Access = [.. AccessSentences.Defaults.Access, .. written] };

    private static MappedItem Item(string id, params string[] tags) => new(id, new EntryName("services", id), tags, []);

    private static ProjectRecord Record(string id, string name, params (string Id, string Name)[] stages) => new(id, name, [.. stages.Select(stage => new ProjectStageId(stage.Id, stage.Name))], []);

    private static AccessMap Map(IReadOnlyList<ProjectRecord> records, params MappedItem[] items) => new(_key, records, items, new HashSet<string>());

    private static AccessRule Decide(AccessMap map, AccessSentences sentences, string item) =>
        map.Follow(sentences).Request(_agent, AccessActions.Read, item, "KEY", _secret)!.Decide(default).Answer;

    private LinkedAccess Real(AccessSentences sentences) => LinkedAccess.Read(_vault, sentences);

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
