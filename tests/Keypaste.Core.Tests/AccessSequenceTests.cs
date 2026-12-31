using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Real vaults changed as a person changes them, beside what the person knows: a project and a stage are the same one through a rename
/// and another one once deleted, whatever its name. The answer expected comes from that alone. A failing run is shrunk to its fewest steps.
/// </summary>
internal sealed class AccessSequenceModel : IDisposable
{
    private const int _casesInAVault = 20;
    private static readonly Who _agent = Who.Agent("claude-code");
    private static readonly string[] _names = ["shop", "Shop", "caf\u00e9", "cafe\u0301", "a b", "store"];
    private static readonly string[] _stages = ["dev", "prod", "prod-eu", "live"];
    private static readonly RuledType _secret = new(FieldType.Secret);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-access-sequence-").FullName;
    private Vault? _vault;
    private int _cases;

    internal sealed record Step(int Kind, int One, int Two, int Three, bool Follow);

    internal sealed record Case(bool StageOnly, bool Yes, bool Counted, IReadOnlyList<Step> Before, IReadOnlyList<Step> After);

    internal static void Run(int seed, int rounds, bool yes, bool alwaysFollow)
    {
        using var model = new AccessSequenceModel();
        var random = new Random(seed);
        Dictionary<string, (int Count, string Text)> failures = [];
        var checkedRequests = 0;

        for (var round = 0; round < rounds; round++)
        {
            var stageOnly = random.Next(2) == 0;
            var made = new Case(stageOnly, yes, !yes && stageOnly && random.Next(2) == 0, Steps(random, 6, true), Steps(random, random.Next(1, 7), alwaysFollow));

            if (model.Fails(made, ref checkedRequests) is not { } failed)
            {
                continue;
            }

            var small = model.Shrink(made, failed.Class);
            var kind = $"{failed.Class} stage={small.StageOnly} counted={small.Counted}";
            var text = model.Told(small);
            failures[kind] = failures.TryGetValue(kind, out var held) ? (held.Count + 1, held.Text.Length <= text.Length ? held.Text : text) : (1, text);
        }

        Assert.True(checkedRequests > rounds / 2, $"{checkedRequests} requests");
        Assert.True(failures.Count == 0, $"seed {seed} rounds {rounds} requests {checkedRequests}\n" + string.Join("\n", failures.Select(failure => $"Expected: [{failure.Value.Count}x] {failure.Key}: {failure.Value.Text}")));
    }

    public void Dispose()
    {
        _vault?.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private static List<Step> Steps(Random random, int count, bool follow) =>
        [.. Enumerable.Range(0, count).Select(_ => new Step(random.Next(13), random.Next(60), random.Next(60), random.Next(60), follow || random.Next(2) == 0))];

    private Case Shrink(Case made, string kind)
    {
        for (var changed = true; changed;)
        {
            changed = false;

            foreach (var smaller in made.After.Select((_, at) => made with { After = [.. made.After.Where((_, index) => index != at)] })
                .Concat(made.Before.Select((_, at) => made with { Before = [.. made.Before.Where((_, index) => index != at)] })))
            {
                var ignored = 0;

                if (Fails(smaller, ref ignored)?.Class == kind)
                {
                    (made, changed) = (smaller, true);
                    break;
                }
            }
        }

        return made;
    }

    private string Told(Case made)
    {
        var ignored = 0;
        List<string> told = [];
        var failed = Fails(made, ref ignored, told);
        return $"{string.Join("; ", told)} => {failed?.Text}";
    }

    private Vault Fresh()
    {
        if (_vault is null || _cases % _casesInAVault == 0)
        {
            _vault?.Dispose();
            _vault = ClaimedVault.Create(Path.Combine(_directory, $"{_cases}.kdbx"), EnvStoreTests.MasterPassword);
        }

        _cases++;
        return _vault;
    }

    private (string Class, string Text)? Fails(Case made, ref int requests, List<string>? told = null)
    {
        var vault = Fresh();
        var identity = VaultIdentity.Of(_directory, vault.Path);
        var world = new World(vault, _cases);
        world.Add("shop", "dev", shared: false);
        var target = world.Projects[0];
        made.Before.ToList().ForEach(step => world.Do(step, told));

        if (target.Gone || (made.StageOnly && !target.Stages.Exists(held => !held.Gone)))
        {
            return null;
        }

        var stage = made.StageOnly ? target.Stages.First(held => !held.Gone) : null;
        var known = AccessMaps.Known(vault, "vault", identity);
        var place = AccessMaps.PlaceIn(vault, known.Id, target.Name, stage?.Name);
        AccessSentence[] written = made.Yes
            ? [new("it", _agent, AccessActions.Read, place, null, AccessRule.Allow)]
            : [new("wide", _agent, AccessActions.Read, AccessPlace.Everywhere, null, AccessRule.Allow), new("it", Who.AllAgents, AccessActions.Read, place, null, AccessRule.Block)];
        // All of the vault can be found, so only where the item is decides.
        SightSentence all = new("all", Who.AllAgents, AccessPlace.Everywhere, Sight.Shown);
        var sentences = AccessMaps.Over([known], written) with { Seen = [.. AccessSentences.Defaults.Seen, all] };

        // The stage is refused as production, which its name says when it is first read or else the person, and no name after.
        if (made.Counted)
        {
            sentences = AccessMaps.Over([known], [written[0], written[1] with { Place = new AccessPlace { Stages = StageKind.Production } }]) with { Seen = sentences.Seen, Stages = EnvProfileNames.IsProtected(stage!.Name) ? [] : [new KnownStage(place.Stage!, IsProduction: true)] };
        }

        told?.Add($"WRITE {(made.Yes ? "yes" : made.Counted ? "never in production + yes everywhere" : "never + yes everywhere")} {target.Name}/{stage?.Name}");
        var kept = LinkedAccess.Read(vault, identity, sentences).Sentences;

        foreach (var step in made.After)
        {
            world.Do(step, told);

            if (step.Follow)
            {
                told?.Add("follow");
                kept = LinkedAccess.Read(vault, identity, kept).Sentences;
            }
        }

        var access = LinkedAccess.Read(vault, identity, kept);
        var hasEnded = target.Gone || stage is { Gone: true };
        bool IsTargets(Stage held) => held.Project == target && (stage is null || held == stage);

        foreach (var item in world.Items.Where(item => item.Live))
        {
            foreach (var asked in world.TagsOf(item).Select(tag => (KeyStage?)new KeyStage(tag.Project, tag.Environment)).Append(null))
            {
                requests++;
                var answer = access.Request(_agent, AccessActions.Read, item.Id, "KEY", _secret, asked)!.Decide(default).Answer;
                var judged = item.In.Where(held => asked is null || held.Value == (asked.Project, asked.Stage)).Select(held => held.Key).ToList();
                var text = $"{item.Id[^4..]} [{string.Join(",", item.In.Values)}] certain {item.IsCertain} asked {asked?.Project}/{asked?.Stage} is {answer}, told {string.Join(",", access.Attention.Select(told => told.State))}";

                if (made.Yes)
                {
                    var isIn = !hasEnded && judged.Count > 0 && judged.TrueForAll(IsTargets);

                    if (answer == AccessRule.Allow && !isIn && (item.IsCertain || !item.In.Keys.Any(IsTargets) || hasEnded))
                    {
                        return (hasEnded ? "yes-after-end" : "yes-elsewhere", text);
                    }

                    if (isIn && item.IsCertain && answer != AccessRule.Allow)
                    {
                        return ("yes-lost-in-place", text);
                    }
                }
                else if (answer != AccessRule.Block && (judged.Exists(IsTargets) || (asked is null && item.Was.Any(IsTargets))))
                {
                    return (hasEnded ? "never-lost-after-end" : "never-lost-in-place", text);
                }
                else if (answer != AccessRule.Allow && !hasEnded && !made.Counted && item.IsCertain && !item.Was.Any(IsTargets))
                {
                    return ("never-elsewhere", text);
                }
            }
        }

        return null;
    }

    internal sealed class Stage(Project project, string name)
    {
        internal Project Project { get; } = project;

        internal string Name { get; set; } = name;

        internal bool Gone { get; set; }
    }

    internal sealed class Project(string name)
    {
        internal string Name { get; set; } = name;

        internal bool Gone { get; set; }

        internal List<Stage> Stages { get; } = [];
    }

    internal sealed class Entry(string id)
    {
        internal string Id { get; } = id;

        internal bool Live { get; set; } = true;

        /// <summary>Whether its tags can mean only what they did when written: not once it came back from Trash to a changed name.</summary>
        internal bool IsCertain { get; set; } = true;

        /// <summary>Each stage it is in, and how its tag spells it, which is an old name for one that was in Trash through a rename.</summary>
        internal Dictionary<Stage, (string Project, string Stage)> In { get; } = [];

        /// <summary>Each stage it was in and the person didn't take it out of.</summary>
        internal HashSet<Stage> Was { get; } = [];

        /// <summary>For each stage it brought back from Trash, the deleted one that was.</summary>
        internal Dictionary<Stage, Stage> Earlier { get; } = [];
    }

    private sealed class World(Vault vault, int number)
    {
        internal List<Project> Projects { get; } = [];

        internal List<Entry> Items { get; } = [];

        internal IReadOnlyList<ProjectMembership> TagsOf(Entry item) =>
            [.. Held(item).Tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => new ProjectMembership(tag.Project!, tag.Environment!)).Distinct()];

        internal void Add(string name, string stage, bool shared)
        {
            var project = $"{name} {number}";
            var place = new EntryName(shared ? "services" : EnvConvention.GroupPath(project), $"item {number}-{Items.Count}");
            vault.CreateVariableItem(place, Tag(project, stage), new FieldWrite("KEY", "x", Protect: true));
            var item = new Entry(vault.EntryUuid(place)!);
            Items.Add(item);
            Join(item, project, stage);
        }

        internal void Do(Step step, List<string>? told)
        {
            var name = _names[step.One % _names.Length];
            var stage = _stages[step.Two % _stages.Length];
            var live = Projects.Where(project => !project.Gone).ToList();
            var picked = live.Count == 0 ? null : live[step.One % live.Count];
            var pickedStages = picked?.Stages.Where(held => !held.Gone).ToList() ?? [];
            var pickedStage = pickedStages.Count == 0 ? null : pickedStages[step.Three % pickedStages.Count];
            var items = Items.Where(item => item.Live).ToList();
            var item = items.Count == 0 ? null : items[step.Three % items.Count];

            switch (step.Kind)
            {
                case 0 or 1:
                    told?.Add($"add {(step.Kind == 1 ? "shared" : "own")} item to {name}/{stage}");
                    Add(name, stage, step.Kind == 1);
                    break;
                case 2 when item is not null && vault.AddTag(Held(item).Name!, Tag($"{name} {number}", stage)):
                    told?.Add($"tag {item.Id[^4..]} into {name}/{stage}");
                    Join(item, $"{name} {number}", stage);
                    break;
                case 3 when item is { IsCertain: true, In.Count: > 0 }:
                    var (off, spelled) = item.In.ElementAt(step.Two % item.In.Count);
                    told?.Add($"untag {item.Id[^4..]} from {spelled}");
                    Assert.True(vault.RemoveTags(Held(item).Name!, [Tag(spelled.Project, spelled.Stage)]));
                    item.In.Remove(off);

                    for (var leaving = off; leaving is not null; leaving = item.Earlier.GetValueOrDefault(leaving))
                    {
                        item.Was.Remove(leaving);
                    }

                    break;
                case 4 or 5 when picked is not null:
                    var renamed = $"{_names[step.Two % _names.Length]} {number}";
                    var emptied = Named(renamed);

                    if (renamed != picked.Name && ProjectRename.Preview(vault, picked.Name, renamed).TryApply(vault, out _))
                    {
                        told?.Add($"rename {picked.Name} to {renamed}");
                        End(emptied);
                        picked.Name = renamed;
                        Respell();
                    }

                    break;
                case 6 when picked is not null && pickedStage is not null:
                    var taken = picked.Stages.Find(held => !held.Gone && held.Name == stage);

                    if (stage != pickedStage.Name && StageRename.Preview(vault, picked.Name, pickedStage.Name, stage).TryApply(vault, out _))
                    {
                        told?.Add($"rename stage {picked.Name}/{pickedStage.Name} to {stage}");
                        End(taken);
                        pickedStage.Name = stage;
                        Respell();
                    }

                    break;
                case 7 or 8 when picked is not null && ProjectDeletion.Preview(vault, picked.Name).TryApply(vault, out _):
                    told?.Add($"delete {picked.Name}");
                    End(picked);
                    break;
                case 9 when picked is not null && pickedStage is not null && StageRemoval.Preview(vault, picked.Name, pickedStage.Name).TryApply(vault, out _):
                    told?.Add($"delete stage {picked.Name}/{pickedStage.Name}");
                    End(pickedStage);
                    break;
                case 10 when Items.Exists(each => !each.Live):
                    var back = Items.Where(each => !each.Live).ElementAt(step.Three % Items.Count(each => !each.Live));
                    told?.Add($"restore {back.Id[^4..]} [{string.Join(",", back.In.Values)}]");
                    Assert.NotEqual(RestoreOutcome.NothingMatched, vault.RestoreRecycled(RecycledEntryId.FromUuidHex(back.Id)));
                    Restored(back);
                    break;
                case 11 when item is not null:
                    told?.Add($"trash {item.Id[^4..]}");
                    Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(Held(item).Name!));
                    item.Live = false;
                    break;
                case 12 when item is { IsCertain: true } && picked is not null && item.In.Keys.Any(held => held.Project == picked) && Named($"{name} {number}") is null:
                    // What it is in gets another name while it is in Trash, and another project the old one.
                    var former = picked.Name;
                    var next = $"{name} {number}";
                    var formerly = former[..former.LastIndexOf(' ')];
                    var itsStage = item.In.First(each => each.Key.Project == picked).Value.Stage;
                    told?.Add($"add own item to {former}/{itsStage}");
                    Add(formerly, itsStage, shared: false);

                    // An emptied group of the name is in the way.
                    if (ProjectRename.Preview(vault, former, next).Refusal is not null)
                    {
                        break;
                    }

                    Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(Held(item).Name!));
                    item.Live = false;
                    Assert.True(ProjectRename.Preview(vault, former, next).TryApply(vault, out var problem), problem);
                    picked.Name = next;
                    Respell();
                    Add(formerly, itsStage, shared: false);
                    Assert.NotEqual(RestoreOutcome.NothingMatched, vault.RestoreRecycled(RecycledEntryId.FromUuidHex(item.Id)));
                    Restored(item);
                    told?.Add($"trash {item.Id[^4..]}, rename {former} to {picked.Name}, make another {former}, restore");
                    break;
                default:
                    break;
            }
        }

        private static string Tag(string project, string stage) => ProjectTag.TryFor(project, stage, out var written, out var error) ? written : throw new InvalidOperationException(error);

        private MappedItem Held(Entry item) => vault.ReadAccessPlaces().Items.Single(held => string.Equals(held.Id, item.Id, StringComparison.OrdinalIgnoreCase));

        private Project? Named(string name) => Projects.Find(project => !project.Gone && project.Name == name);

        private void Join(Entry item, string name, string stage)
        {
            if (Named(name) is not { } project)
            {
                Projects.Add(project = new Project(name));
            }

            if (project.Stages.Find(held => !held.Gone && held.Name == stage) is not { } joined)
            {
                project.Stages.Add(joined = new Stage(project, stage));
            }

            item.In[joined] = (name, stage);
            item.Was.Add(joined);
        }

        private void End(Project? project)
        {
            if (project is not null)
            {
                project.Gone = true;
                project.Stages.ForEach(End);
            }
        }

        /// <summary>An item that was only there is in Trash with its tags now, and any other lost only the tag.</summary>
        private void End(Stage? stage)
        {
            if (stage is null)
            {
                return;
            }

            stage.Gone = true;
            var left = vault.ReadAccessPlaces().Items.Select(held => held.Id.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);

            foreach (var item in Items.Where(item => item.Live && !item.IsCertain && !item.In.ContainsKey(stage)))
            {
                item.Live = left.Contains(item.Id.ToUpperInvariant());
            }

            foreach (var item in Items.Where(item => item.Live && item.In.ContainsKey(stage)))
            {
                item.Live = left.Contains(item.Id.ToUpperInvariant());

                if (item.Live)
                {
                    item.In.Remove(stage);
                }
            }
        }

        /// <summary>A rename changes the tags of every item but those in Trash.</summary>
        private void Respell()
        {
            foreach (var item in Items.Where(item => item.Live))
            {
                foreach (var held in item.In.Keys.ToList())
                {
                    item.In[held] = (held.Project.Name, held.Name);
                }
            }
        }

        /// <summary>What it was in may have another name now, or be gone, and then comes back as a new one under a name nobody took.</summary>
        private void Restored(Entry item)
        {
            item.Live = true;

            foreach (var (stage, spelled) in item.In.ToList())
            {
                if (!stage.Gone)
                {
                    item.IsCertain &= spelled == (stage.Project.Name, stage.Name);
                    continue;
                }

                item.In.Remove(stage);

                // A project comes back with its first item, and a stage alone to its project, which has the name still.
                if (stage.Project.Gone ? Named(spelled.Project) is null : stage.Project.Name == spelled.Project && !stage.Project.Stages.Exists(held => !held.Gone && held.Name == spelled.Stage))
                {
                    Join(item, spelled.Project, spelled.Stage);
                    item.Earlier[item.In.Single(held => held.Value == spelled).Key] = stage;
                }
                else
                {
                    item.IsCertain = false;
                }
            }
        }
    }
}

[Trait("Level", "Integration")]
public sealed class AccessSequenceNeverTests
{
    [Theory]
    [InlineData(101, true)]
    [InlineData(102, true)]
    [InlineData(103, false)]
    [InlineData(104, false)]
    public void WithRecords(int seed, bool follow) => AccessSequenceModel.Run(seed, 150, yes: false, follow);
}

[Trait("Level", "Integration")]
public sealed class AccessSequenceYesTests
{
    [Theory]
    [InlineData(201, true)]
    [InlineData(202, true)]
    [InlineData(203, false)]
    [InlineData(204, false)]
    public void Generated(int seed, bool follow) => AccessSequenceModel.Run(seed, 150, yes: true, follow);
}
