using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What a screen says of one item, from its access read alone, is what the whole vault's access says of it. Four hundred made-up sets of
/// rules name every kind of place, asks, nevers, yeses, ends and overrides, over a vault that keeps changing: items in two projects, two of
/// one name, one in the Trash, links to other items, renamed fields, unlinked tags, production, and folders and a project deleted.
/// </summary>
[Trait("Level", "Integration")]
public sealed class OneItemsAccessTests(ITestOutputHelper output) : IDisposable
{
    private const int _rounds = 100;

    private static readonly DateTimeOffset _now = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Who[] _askers = [Who.AllAgents, Who.Agent("claude-code"), Who.Agent("cursor"), Who.Terminals];
    private static readonly AccessActions[] _actions = [.. Enum.GetValues<AccessActions>().Where(action => System.Numerics.BitOperations.IsPow2((int)action))];
    private static readonly string[] _patterns = ["**", "Work/*", "Work/**", "*/Mail", "Mail", "env/**", "**/API*", "["];
    private static readonly string[] _fields = ["API_KEY", "TOKEN", "LOGIN_KEY", "RENAMED", "ORIGINAL", "password", "username", "totp", "Key"];
    private static readonly RuledType[] _kinds = [new(FieldType.Secret), new(FieldType.Text), new(FieldType.PrivateKey), new(FieldType.OneTimeCode), new(FieldType.OneTimeCode, SetupKey: true)];

    private readonly AccessVault _made = new();

    private Vault Vault => _made.Vault;

    public void Dispose() => _made.Dispose();

    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    public void An_item_read_alone_answers_as_it_does_in_the_whole_vault(int seed)
    {
        var random = new Random(seed);
        var items = Fill();
        var gone = items[^1];
        HashSet<string> decided = [];
        HashSet<AccessRule> answers = [];
        var (asked, copies, formerly) = (0, 0, 0);

        for (var round = 0; round < _rounds; round++)
        {
            Change(round);
            var sentences = Rules(random, items);
            var whole = _made.Read(sentences);
            copies += whole.MayBe.Count > 0 ? 1 : 0;
            var places = whole.Sentences.Access.Concat<AccessStatement>(whole.Sentences.Seen).ToLookup(said => said.Id, said => (said.IsDefault ? "default " : "") + PartOf(said.Place) + (said is AccessSentence { SetsAside.Count: > 0 } ? " set aside" : ""));

            foreach (var item in items)
            {
                var alone = _made.ReadFor(sentences, item);
                Assert.Equal(whole.Askers, alone.Askers);
                Assert.Equal(whole.StagesOf(item), alone.StagesOf(item));
                Assert.Equal(whole.AttachmentsOf(item), alone.AttachmentsOf(item));
                Assert.Equal(whole.MayBe, alone.MayBe);
                var left = whole.StagesOf(item).Take(1).ToHashSet();

                foreach (var who in _askers)
                {
                    Assert.Equal(whole.Reads(who), alone.Reads(who));

                    foreach (var (action, field, kind) in Enumerable.Range(0, 12).Select(_ => (_actions[random.Next(_actions.Length)], RequestSubject.OfField(_fields[random.Next(_fields.Length)]), _kinds[random.Next(_kinds.Length)])))
                    {
                        foreach (var stage in whole.StagesOf(item).Prepend(null))
                        {
                            var marked = random.Next(4) == 0;
                            var expected = whole.Request(who, action, item, field, kind, stage, marked);
                            var actual = alone.Request(who, action, item, field, kind, stage, marked);
                            var said = expected?.Decide(_now);

                            Assert.True(said == actual?.Decide(_now), $"seed {seed} round {round}: {who} {action} {field} of {item} in {stage} is {said} in the vault and {actual?.Decide(_now)} alone");
                            Assert.Equal(expected?.Sees(_now), actual?.Sees(_now));
                            Assert.Equal(whole.RequestWithout(who, action, item, field, kind, left)?.Decide(_now), alone.RequestWithout(who, action, item, field, kind, left)?.Decide(_now));

                            if (said is not null)
                            {
                                asked++;
                                answers.Add(said.Answer);
                                decided.UnionWith(places[said.By ?? string.Empty]);
                                formerly += field.Name == "RENAMED" && whole.Sentence(said.By) is { Place.Field.Name: "ORIGINAL" } ? 1 : 0;
                            }
                        }
                    }
                }

                foreach (var kind in _kinds)
                {
                    Assert.Equal(AgentGain.Reader(whole, item, "Key", kind, _now), AgentGain.Reader(alone, item, "Key", kind, _now));
                }

                Assert.Equal(AgentGain.ByType(whole, item, "API_KEY", FieldType.Secret, FieldType.Text, _now), AgentGain.ByType(alone, item, "API_KEY", FieldType.Secret, FieldType.Text, _now));
            }

            Assert.Empty(whole.Find(gone));
            Assert.Empty(_made.ReadFor(sentences, gone).Find(gone));
        }

        output.WriteLine($"{asked} requests; decided by {string.Join(", ", decided.Order(StringComparer.Ordinal))}");
        Assert.Equal(3, answers.Count);
        Assert.True(copies > 0 && formerly > 0, $"{copies} unsettled copies, {formerly} answers by a former name");
        Assert.Superset(
            new HashSet<string> { "everywhere", "in sight", "project", "stage", "Any", "Development", "Production", "None", "outside", "folder", "kind in folder", "item", "field", "fields", "pattern", "project by name", "item set aside", "everywhere set aside" },
            decided);
    }

    /// <summary>Makes the vault and returns its items' UUIDs, the one in the Trash last.</summary>
    private List<string> Fill()
    {
        List<string> items =
        [
            _made.Key("shop", "dev", "API_KEY").Item!, _made.Key("shop", "prod", "API_KEY").Item!, _made.Key("shop", "prod", "TOKEN").Item!, _made.Key("blog", "dev", "TOKEN").Item!,
            Item("Work", "Mail", ItemKind.Login), Item("Work", "Mail", ItemKind.Login), Item("Home", "Mail", ItemKind.Login), Item("Work/Bank", "Card", ItemKind.Card), Item("", "Loose", ItemKind.None),
            Item("Home", "Passport", ItemKind.Identity), Item("Home", "Note", ItemKind.SecureNote), Item("Work", "Shared", ItemKind.ApiKey), Item("Work", "Unlinked", ItemKind.Server), Item("Work", "Deleted", ItemKind.Login),
        ];

        var card = Named("Work/Bank", "Card");
        Assert.True(Vault.SetFields(Named("", "Loose"), [new FieldWrite("LOGIN_KEY", FieldReferences.To(card, "password"), Type: FieldType.Reference), new FieldWrite("API_KEY", "{PASSWORD} and {USERNAME}")]));
        Assert.True(Vault.SetFields(card, [new FieldWrite("Key", "made up", Type: FieldType.PrivateKey)]));
        var passport = Named("Home", "Passport");
        Assert.True(Vault.SetFields(passport, [new FieldWrite("ORIGINAL", "made up"), new FieldWrite("Key", "made up")]));
        Assert.Equal(ItemEditOutcome.Edited, Vault.EditItem(passport, new ItemEdit { Fields = [new FieldEdit("ORIGINAL", "RENAMED")] }).Outcome);
        var shared = Named("Work", "Shared");
        Assert.True(Vault.SetFields(shared, [new FieldWrite("API_KEY", "made up"), new FieldWrite("TOKEN", "made up")]));
        Assert.True(Vault.AddTag(shared, "env:shop:prod") && Vault.AddTag(shared, "env:blog"));
        _ = Vault.ConfirmMemberships(shared);
        Assert.NotEqual(DeletionOutcome.NothingMatched, Vault.RemoveEntry(Named("Work", "Deleted")));
        return items;

        string Item(string folder, string title, ItemKind kind)
        {
            var before = Vault.ReadItems().Select(item => item.Name.Uuid).ToHashSet();
            Vault.AddEntry(new VaultEntry { GroupPath = folder, Title = title, Username = "ana", Password = "made up", Kind = kind });
            return Vault.ReadItems().Single(item => !before.Contains(item.Name.Uuid)).Name.Uuid!;
        }
    }

    // What another program, a sync or the person does to the vault between two sets of rules.
    private void Change(int round)
    {
        switch (round)
        {
            case 15:
                ForeignTag("env:shop:dev");
                break;
            case 30:
                Assert.True(Vault.RemoveTags(Named("Work", "Shared"), ["env:blog"]));
                break;
            case 45:
                Assert.Equal(GroupOutcome.Renamed, Vault.RenameGroup("Home", "Family", out _));
                break;
            case 60:
                Assert.Equal(GroupOutcome.Deleted, Vault.DeleteGroup("Work/Bank"));
                break;
            case 75:
                ProjectRecords.Delete(Vault, "blog", "dev");
                break;
            default:
                break;
        }
    }

    // A tag with no link of keypaste's own beside it, as another KeePass app adds one.
    private void ForeignTag(string tag)
    {
        var name = Named("Work", "Unlinked");
        Assert.True(Vault.SetFields(name, [new FieldWrite("API_KEY", "made up")]));
        Assert.True(Vault.AddTag(name, tag));
    }

    private EntryName Named(string folder, string title) => Vault.ReadItems().First(item => item.Name.GroupPath == folder && item.Name.Title == title).Name;

    private AccessSentences Rules(Random random, List<string> items)
    {
        var held = _made.Current.Sentences;
        List<AccessSentence> access = [.. held.Access];
        List<SightSentence> seen = [.. held.Seen];

        for (var said = random.Next(3, 12); said > 0; said--)
        {
            var place = Place(random, items);
            var who = _askers[random.Next(_askers.Length)];
            access.Add(new AccessSentence(AccessStatement.NewId(), who, Some(random), place, random.Next(3) == 0 ? _kinds[random.Next(_kinds.Length)] : null, (AccessRule)random.Next(3))
            {
                End = random.Next(6) switch { 0 => AccessEnd.At(_now.AddDays(-1)), 1 => AccessEnd.At(_now.AddDays(1)), 2 => AccessEnd.AtLock, _ => null },
                Kept = place.IsWide ? random.Next(3) == 0 ? new ScopeKept([Place(random, items)], [ItemKind.Login, ItemKind.Card], random.Next(2) == 0) : TestRules.Everything : null,
                SetsAside = random.Next(3) == 0 ? [.. access.Where(_ => random.Next(2) == 0).Select(each => each.Id)] : [],
            });
        }

        for (var said = random.Next(4); said > 0; said--)
        {
            seen.Add(new SightSentence(AccessStatement.NewId(), _askers[random.Next(_askers.Length)], Place(random, items, inSight: false), (Sight)random.Next(3))
            {
                Choices = random.Next(2) == 0 ? [Place(random, items, inSight: false)] : [],
            });
        }

        return held with
        {
            // Now and then the file may be a copy of the vault the rules are for, which nobody said yet.
            Vaults = random.Next(8) == 0 ? [.. held.Vaults.Select(known => known with { Key = "where it was" })] : held.Vaults,
            Access = access,
            Seen = random.Next(3) == 0 ? seen : [.. seen, new SightSentence(AccessStatement.NewId(), Who.AllAgents, AccessPlace.Everywhere, Sight.Shown)],
            Reading = [new ReadingSentence("all", Who.AllAgents, random.Next(5) > 0), .. random.Next(3) == 0 ? [new ReadingSentence("own", _askers[1], random.Next(4) > 0) { SetsAside = [.. access.Take(2).Select(each => each.Id)] }] : Array.Empty<ReadingSentence>()],
            Stages = [.. held.Stages, .. random.Next(4) == 0 ? [new KnownStage(_made.Place("shop", "dev").EnvironmentId, IsProduction: true)] : Array.Empty<KnownStage>()],
        };
    }

    private static AccessActions Some(Random random) =>
        random.Next(3) == 0 ? _actions.Aggregate((one, other) => one | other) : _actions[random.Next(_actions.Length)] | _actions[random.Next(_actions.Length)];

    private AccessPlace Place(Random random, List<string> items, bool inSight = true)
    {
        var here = new AccessPlace { Vault = _made.Current.Vault };
        var item = here with { Item = items[random.Next(items.Count)] };
        var place = _made.Places[random.Next(_made.Places.Count)];
        var folders = Vault.ReadAccessPlaces().Folders.Where(folder => !folder.Value.Name.StartsWith("env", StringComparison.Ordinal)).ToList();
        var folder = folders[random.Next(folders.Count)];
        var inFolder = here with { Folder = random.Next(8) == 0 ? "00112233445566778899aabbccddeeff" : folder.Key, FolderName = folder.Value.Name };

        return random.Next(13) switch
        {
            0 or 1 => item,
            2 when random.Next(2) == 0 => here with { Item = items[9], Field = RequestSubject.OfField("ORIGINAL") },
            2 => item with { Field = RequestSubject.OfField(_fields[random.Next(_fields.Length)]) },
            3 => here with { Project = place.ProjectId },
            4 => here with { Project = place.ProjectId, Stage = place.EnvironmentId },
            5 => here with { Names = new ProjectNames(random.Next(3) == 0 ? "elsewhere" : place.Project, random.Next(2) == 0 ? place.Environment : null) { IsExpected = random.Next(2) == 0 } },
            6 => here with { Stages = (StageKind)random.Next(4) },
            7 => here with { Outside = (OutsideKind)random.Next(5) },
            8 => inFolder,
            9 => inFolder with { Outside = (OutsideKind)random.Next(5) },
            10 => here with { Fields = (FieldGroup)random.Next(5) },
            11 => here with { Pattern = _patterns[random.Next(_patterns.Length)] },
            _ when inSight && random.Next(2) == 0 => here with { InSight = true },
            _ => random.Next(2) == 0 ? here : AccessPlace.Everywhere,
        };
    }

    private static string PartOf(AccessPlace place) => place switch
    {
        { InSight: true } => "in sight",
        { Field: not null } => "field",
        { Item: not null } => "item",
        { Stage: not null } => "stage",
        { Project: not null } => "project",
        { Names: not null } => "project by name",
        { Stages: { } stages } => stages.ToString(),
        { Folder: not null, Outside: not null } => "kind in folder",
        { Folder: not null } => "folder",
        { Outside: not null } => "outside",
        { Fields: not null } => "fields",
        { Pattern: not null } => "pattern",
        _ => "everywhere",
    };
}
