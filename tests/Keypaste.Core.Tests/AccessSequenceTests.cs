using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A vault as a person sees it, where a project and a stage are the same one through a rename and another one once deleted. The answer
/// expected comes from that alone. A failing run is shrunk to its fewest steps.
/// </summary>
internal static class AccessSequenceModel
{
    private const string _vault = "v1";
    private static readonly Who _agent = Who.Agent("claude-code");
    private static readonly string[] _names = ["shop", "Shop", "caf\u00e9", "cafe\u0301", "a b", "store"];
    private static readonly string[] _stages = ["dev", "prod", "prod-eu", "live"];
    private static readonly RuledType _secret = new(FieldType.Secret);

    internal sealed record Step(int Kind, int One, int Two, int Three, bool Follow);

    internal sealed record Case(bool Records, bool Pinned, bool StageOnly, bool Yes, IReadOnlyList<Step> Before, IReadOnlyList<Step> After);

    internal static void Run(int seed, int rounds, bool yes, bool alwaysFollow, bool records)
    {
        var random = new Random(seed);
        Dictionary<string, (int Count, string Text)> failures = [];
        var checkedRequests = 0;

        for (var round = 0; round < rounds; round++)
        {
            var made = new Case(records, random.Next(2) == 0, random.Next(2) == 0, yes, Steps(random, 6, true), Steps(random, random.Next(1, 7), alwaysFollow));

            if (Fails(made, ref checkedRequests) is not { } failed)
            {
                continue;
            }

            var small = Shrink(made, failed.Class);
            var kind = $"{failed.Class} pinned={small.Pinned} stage={small.StageOnly}";
            var text = Told(small);
            failures[kind] = failures.TryGetValue(kind, out var held) ? (held.Count + 1, held.Text.Length <= text.Length ? held.Text : text) : (1, text);
        }

        Assert.True(checkedRequests > rounds, $"{checkedRequests} requests");
        Assert.True(failures.Count == 0, $"seed {seed} rounds {rounds} requests {checkedRequests}\n" + string.Join("\n", failures.Select(failure => $"Expected: [{failure.Value.Count}x] {failure.Key}: {failure.Value.Text}")));
    }

    private static List<Step> Steps(Random random, int count, bool follow) =>
        [.. Enumerable.Range(0, count).Select(_ => new Step(random.Next(12), random.Next(60), random.Next(60), random.Next(60), follow || random.Next(2) == 0))];

    private static Case Shrink(Case made, string kind)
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

    private static string Told(Case made)
    {
        var ignored = 0;
        List<string> told = [];
        var failed = Fails(made, ref ignored, told);
        return $"{string.Join("; ", told)} => {failed?.Text}";
    }

    private static (string Class, string Text)? Fails(Case made, ref int requests, List<string>? told = null)
    {
        var world = new World(made.Records);
        world.Make("shop", "dev");
        var target = world.Projects[0];
        made.Before.ToList().ForEach(step => world.Do(step, told));

        if (target.Deleted || (made.StageOnly && target.Stages.Count == 0))
        {
            return null;
        }

        var stage = made.StageOnly ? target.Stages[0] : null;
        var place = new AccessPlace { Vault = made.Pinned ? _vault : null, Project = target.Name, Stage = stage?.Name };
        var wide = new AccessSentence("wide", _agent, AccessActions.Read, AccessPlace.Everywhere, null, AccessRule.Allow);
        AccessSentence[] written = made.Yes ? [new("it", _agent, AccessActions.Read, place, null, AccessRule.Allow)] : [wide, new("it", Who.AllAgents, AccessActions.Read, place, null, AccessRule.Block)];
        told?.Add($"WRITE {(made.Yes ? "yes" : "never + yes everywhere")} {target.Name}/{stage?.Name}");
        var kept = world.Map().Follow(AccessSentences.Defaults with { Access = [.. AccessSentences.Defaults.Access, .. written] }).Sentences;
        HashSet<string> heldItems = [];
        var ended = false;
        HashSet<string> first = [.. world.Items.Where(item => item.Tags.Any(tag => tag.Project == target.Name && tag.Stage == stage?.Name)).Select(item => item.Id)];

        foreach (var step in made.After)
        {
            var had = target.Deleted ? [] : world.Items.Where(item => item.Live && item.Tags.Any(tag => tag.Project == target.Name && (stage is null || tag.Stage == stage.Name))).Select(item => item.Id).ToList();
            world.Do(step, told);

            if (target.Deleted && !ended)
            {
                ended = true;
                heldItems.UnionWith(had);
            }

            if (step.Follow)
            {
                told?.Add("follow");
                kept = world.Map().Follow(kept).Sentences;
            }
        }

        var map = world.Map();
        var access = map.Follow(kept);
        var isStageGone = stage is not null && !target.Stages.Contains(stage);

        foreach (var item in world.Items.Where(item => item.Live))
        {
            foreach (var asked in item.Tags.Select(tag => (KeyStage?)new KeyStage(tag.Project, tag.Stage)).DefaultIfEmpty(null))
            {
                requests++;
                var answer = access.Request(_agent, AccessActions.Read, item.Id, "KEY", _secret, asked)!.Decide(default).Answer;
                var project = asked is null ? null : world.Named(asked.Project);
                var isIn = !ended && !isStageGone && asked is not null && project == target && (stage is null || stage.Name == asked.Stage);
                var text = $"{item.Id[^2..]} [{string.Join(",", item.Tags)}] asked {asked?.Project}/{asked?.Stage} is {answer}, told {string.Join(",", access.Attention.Select(told => told.State))}";

                if (made.Yes && answer == AccessRule.Allow && !isIn && !(isStageGone && !ended && first.Contains(item.Id)))
                {
                    return (ended ? "yes-after-delete" : isStageGone ? "yes-after-stage-gone" : "yes-elsewhere", text);
                }

                if (made is { Yes: true, Pinned: true, Records: true } && isIn && answer != AccessRule.Allow)
                {
                    return ("yes-lost-in-place", text);
                }

                if (!made.Yes && answer != AccessRule.Block && (isIn || (ended && item.Tags.Count == 0 && heldItems.Contains(item.Id))))
                {
                    return (isIn ? "never-lost-in-place" : "never-lost-after-delete", text);
                }
            }
        }

        return null;
    }

    internal sealed class Stage(string name)
    {
        internal string Name { get; set; } = name;

        internal string Id { get; } = Guid.NewGuid().ToString("N");
    }

    internal sealed class Project(string name)
    {
        internal string Name { get; set; } = name;

        internal bool Deleted { get; set; }

        internal List<Stage> Stages { get; } = [];

        /// <summary>Stages removed, which are the same ones once a key is in them again, until another stage takes the name.</summary>
        internal List<Stage> Removed { get; } = [];
    }

    internal sealed class Entry(string id)
    {
        internal string Id { get; } = id;

        internal bool Live { get; set; } = true;

        internal bool Shared { get; init; }

        internal HashSet<(string Project, string Stage)> Tags { get; set; } = [];
    }

    private sealed class World(bool hasRecords)
    {
        private readonly List<ProjectRecord> _records = [];
        private int _deletions;

        internal List<Project> Projects { get; } = [];

        internal List<Entry> Items { get; } = [];

        internal Project? Named(string name) => Projects.FirstOrDefault(project => !project.Deleted && project.Name == name);

        internal AccessMap Map() => new(_vault, [.. _records], Items.Where(item => item.Live).Select(item => new MappedItem(item.Id, new EntryName("services", item.Id), [.. item.Tags.Select(Tag)], [])), new HashSet<string>());

        internal void Make(string name, string stage) => Add(name, stage, shared: false);

        internal void Do(Step step, List<string>? told)
        {
            var name = _names[step.One % _names.Length];
            var stage = _stages[step.Two % _stages.Length];
            var live = Projects.Where(project => !project.Deleted).ToList();
            var picked = live.Count == 0 ? null : live[step.One % live.Count];
            var items = Items.Where(item => item.Live).ToList();
            var item = items.Count == 0 ? null : items[step.Three % items.Count];

            switch (step.Kind)
            {
                case 0 or 1:
                    told?.Add($"add {(step.Kind == 1 ? "shared" : "own")} item to {name}/{stage}");
                    Add(name, stage, step.Kind == 1);
                    break;
                case 2 when item is not null:
                    told?.Add($"tag {item.Id[^2..]} into {name}/{stage}");
                    Put(item, name, stage);
                    break;
                case 3 when item is { Shared: true, Tags.Count: > 0 }:
                    var off = item.Tags.ElementAt(step.Two % item.Tags.Count);
                    told?.Add($"untag {item.Id[^2..]} from {off}");
                    item.Tags.Remove(off);
                    break;
                case 4 or 5 when hasRecords && picked is not null && Named(_names[step.Two % _names.Length]) is null:
                    var renamed = _names[step.Two % _names.Length];
                    told?.Add($"rename {picked.Name} to {renamed}");
                    items.ForEach(each => each.Tags = [.. each.Tags.Select(tag => tag.Project == picked.Name ? (renamed, tag.Stage) : tag)]);
                    Change(picked.Name, record => record with { Name = renamed, Formerly = [.. record.Formerly.Append(picked.Name).Where(former => former != renamed).Distinct()] });
                    picked.Name = renamed;
                    break;
                case 6 when picked is { Stages.Count: > 0 } && picked.Stages.TrueForAll(held => held.Name != stage) && stage != "dev" && picked.Stages[step.Three % picked.Stages.Count].Name != "dev":
                    var changing = picked.Stages[step.Three % picked.Stages.Count];
                    told?.Add($"rename stage {picked.Name}/{changing.Name} to {stage}");
                    items.ForEach(each => each.Tags = [.. each.Tags.Select(tag => tag == (picked.Name, changing.Name) ? (picked.Name, stage) : tag)]);
                    Change(picked.Name, record => record with { Stages = ProjectRecords.Renaming(record.Stages, changing.Name, stage) });
                    picked.Removed.RemoveAll(held => held.Name == stage);
                    changing.Name = stage;
                    break;
                case 7 or 8 when picked is not null:
                    told?.Add($"delete {picked.Name}");
                    List<(string, string)> taken = [.. items.SelectMany(each => each.Tags.Where(tag => tag.Project == picked.Name).Select(tag => (tag.Stage, each.Id)))];
                    Change(picked.Name, record => ProjectRecords.Retiring(record, [record], $"deletion{++_deletions}", taken));
                    items.ForEach(each => Leave(each, tag => tag.Project == picked.Name));
                    picked.Deleted = true;
                    break;
                case 9 when picked is { Stages.Count: > 1 } && picked.Stages[step.Three % picked.Stages.Count].Name != "dev":
                    var gone = picked.Stages[step.Three % picked.Stages.Count];
                    told?.Add($"delete stage {picked.Name}/{gone.Name}");
                    items.ForEach(each => Leave(each, tag => tag == (picked.Name, gone.Name)));
                    picked.Stages.Remove(gone);
                    picked.Removed.Add(gone);
                    break;
                case 10 when Items.Exists(each => !each.Live):
                    var back = Items.Where(each => !each.Live).ElementAt(step.Three % Items.Count(each => !each.Live));
                    told?.Add($"restore {back.Id[^2..]} [{string.Join(",", back.Tags)}]");
                    back.Live = true;
                    back.Tags.ToList().ForEach(tag => Ensure(tag.Project, tag.Stage));
                    break;
                case 11 when item is not null:
                    told?.Add($"trash {item.Id[^2..]}");
                    item.Live = false;
                    break;
                default:
                    break;
            }
        }

        private static string Tag((string Project, string Stage) tag) => ProjectTag.TryFor(tag.Project, tag.Stage, out var written, out var error) ? written : throw new InvalidOperationException(error);

        /// <summary>A project's own item goes to Trash with its tags; one used elsewhere loses only the tag.</summary>
        private static void Leave(Entry item, Func<(string Project, string Stage), bool> isGone)
        {
            if (!item.Tags.Any(isGone))
            {
                return;
            }

            if (item.Shared || !item.Tags.All(isGone))
            {
                item.Tags.RemoveWhere(tag => isGone(tag));
            }
            else
            {
                item.Live = false;
            }
        }

        private void Add(string name, string stage, bool shared)
        {
            var item = new Entry((Items.Count + 1).ToString("x32", System.Globalization.CultureInfo.InvariantCulture)) { Shared = shared };
            Items.Add(item);
            Put(item, name, stage);
        }

        private void Put(Entry item, string name, string stage)
        {
            item.Tags.Add((name, stage));
            Ensure(name, stage);
            Change(name, record => record.Variables.Any(held => held.Item == item.Id) ? record : record with { Variables = [.. record.Variables, new ProjectVariableId(Guid.NewGuid().ToString("N"), item.Id, "KEY")] });
        }

        /// <summary>A record outlives its project, so a project made again under the name has the same ID, as in the app.</summary>
        private void Ensure(string name, string stage)
        {
            if (Named(name) is not { } project)
            {
                Projects.Add(project = new Project(name));
            }

            if (project.Stages.Find(held => held.Name == stage) is null)
            {
                var back = project.Removed.Find(held => held.Name == stage);
                project.Removed.Remove(back!);
                project.Stages.Add(back ?? new Stage(stage));
            }

            if (!hasRecords)
            {
                return;
            }

            if (!_records.Exists(record => record.Name == name))
            {
                _records.Add(new ProjectRecord(Guid.NewGuid().ToString("N"), name, [], []));
            }

            if (!_records.Exists(record => record.Name == name && record.Stages.Any(held => held.Name == stage)))
            {
                var at = _records.FindIndex(record => record.Name == name);
                _records[at] = _records[at] with { Stages = [.. _records[at].Stages, new ProjectStageId(Guid.NewGuid().ToString("N"), stage)] };
            }
        }

        private void Change(string name, Func<ProjectRecord, ProjectRecord> change)
        {
            for (var at = 0; at < _records.Count; at++)
            {
                _records[at] = _records[at].Name == name ? change(_records[at]) : _records[at];
            }
        }
    }
}

[Trait("Level", "Unit")]
public sealed class AccessSequenceNeverTests
{
    [Theory]
    [InlineData(101, true)]
    [InlineData(102, true)]
    [InlineData(103, false)]
    [InlineData(104, false)]
    public void WithRecords(int seed, bool follow) => AccessSequenceModel.Run(seed, 4000, yes: false, follow, records: true);
}

[Trait("Level", "Unit")]
public sealed class AccessSequenceNeverByNameTests
{
    /// <summary>Without a record nothing tells a renamed project from another, so none is renamed here.</summary>
    [Theory]
    [InlineData(111, true)]
    public void WithoutRecords(int seed, bool follow) => AccessSequenceModel.Run(seed, 4000, yes: false, follow, records: false);
}

[Trait("Level", "Unit")]
public sealed class AccessSequenceYesTests
{
    [Theory]
    [InlineData(201, true, true)]
    [InlineData(202, true, true)]
    [InlineData(203, false, true)]
    [InlineData(204, false, true)]
    [InlineData(211, true, false)]
    [InlineData(212, false, false)]
    public void Generated(int seed, bool follow, bool records) => AccessSequenceModel.Run(seed, 4000, yes: true, follow, records);
}
