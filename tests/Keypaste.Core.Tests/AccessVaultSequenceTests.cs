using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Vault files moved, copied, replaced and put back as a person does it, read in any order, beside what the person knows: which file is which
/// vault, and what they said of each. The answer expected comes from that alone. A failing run is shrunk to its fewest steps.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AccessVaultSequenceTests
{
    private static readonly Who _agent = Who.Agent("claude-code");
    private static readonly string[] _paths = ["v", "w", "x"];
    private static readonly string[] _items = ["01", "02", "03"];
    private static readonly string[] _folders = ["f1", "f2"];

    private sealed record Step(int Kind, int One, int Two);

    [Theory]
    [InlineData(601)]
    [InlineData(602)]
    [InlineData(603)]
    [InlineData(604)]
    public void Generated(int seed)
    {
        var random = new Random(seed);
        var (allowed, refused) = (0, 0);

        for (var round = 0; round < 4000; round++)
        {
            List<Step> steps = [.. Enumerable.Range(0, random.Next(3, 16)).Select(_ => new Step(random.Next(14), random.Next(60), random.Next(60)))];

            if (new World().Run(steps, ref allowed, ref refused) is null)
            {
                continue;
            }

            for (var at = steps.Count - 1; at >= 0; at--)
            {
                List<Step> fewer = [.. steps.Where((_, index) => index != at)];
                steps = new World().Run(fewer, ref allowed, ref refused) is null ? steps : fewer;
            }

            var world = new World();
            var failed = world.Run(steps, ref allowed, ref refused);
            Assert.Fail($"seed {seed} round {round}: {string.Join("; ", world.Told)} => {failed}");
        }

        Assert.True(allowed > 1000 && refused > 1000, $"{allowed} allowed, {refused} refused");
    }

    /// <summary>One vault as the person knows it: a copy is another once it is made.</summary>
    private sealed class Known(string root, Known? copiedFrom)
    {
        internal string Root { get; } = root;

        internal Known? CopiedFrom { get; } = copiedFrom;

        internal string? Id { get; set; }

        internal bool IsAllowed { get; set; }

        /// <summary>The items the person allowed the agent by themselves.</summary>
        internal HashSet<string> Allowed { get; } = [];

        /// <summary>The items and folders the person refused, a copy's among them once they said it is one.</summary>
        internal HashSet<string> Refused { get; } = [];
    }

    /// <summary>A file: the vault it is, each item with the folder it is in, and the folders there are.</summary>
    private sealed record VaultFile(Known Vault, Dictionary<string, string?> Items, HashSet<string> Folders)
    {
        internal VaultFile CopyAs(Known vault) => new(vault, new(Items), [.. Folders]);
    }

    private sealed class World
    {
        private readonly Dictionary<string, VaultFile> _files = [];
        private readonly List<Known> _vaults = [];
        private AccessSentences _kept = AccessSentences.Defaults;

        internal List<string> Told { get; } = [];

        internal string? Run(IReadOnlyList<Step> steps, ref int allowed, ref int refused)
        {
            foreach (var step in steps)
            {
                Do(step);

                foreach (var path in _paths)
                {
                    if (Wrong(path, ref allowed, ref refused) is { } wrong)
                    {
                        return wrong;
                    }
                }
            }

            return null;
        }

        private void Do(Step step)
        {
            var path = _paths[step.One % _paths.Length];
            var free = _paths.FirstOrDefault(each => !_files.ContainsKey(each));
            var item = _items[step.Two % _items.Length];
            var folder = _folders[step.Two / 3 % _folders.Length];

            if (!_files.TryGetValue(path, out var file))
            {
                _files[path] = new VaultFile(New(null), _items.ToDictionary(each => each, _ => (string?)null), [.. _folders]);
                Told.Add($"make {path}");
                return;
            }

            switch (step.Kind)
            {
                case 0 when step.Two % 3 == 0:
                    _files.Remove(path);
                    Told.Add($"delete {path}");
                    break;
                case 1 or 2 when free is not null && !IsSiblingsPath(free, file.Vault):
                    _files.Remove(path);
                    _files[free] = file;
                    Told.Add($"move {path} to {free}");
                    break;
                case 3 when free is not null && !IsSiblingsPath(free, null, file.Vault.Root):
                    _files[free] = file.CopyAs(New(file.Vault));
                    Told.Add($"copy {path} to {free}");
                    break;
                case 4 or 5:
                    file.Items[item] = step.One % 4 == 0 || !file.Folders.Contains(folder) ? null : folder;
                    Told.Add($"put {item} of {path} in {file.Items[item]}");
                    break;
                case 6:
                    file.Folders.Remove(folder);
                    file.Items.Where(held => held.Value == folder).Select(held => held.Key).ToList().ForEach(held => file.Items[held] = null);
                    Told.Add($"delete {folder} of {path}");
                    break;
                case 12 when file.Folders.Contains(folder):
                    Answer(path, file.Vault);
                    var stays = step.One % 2 == 0;
                    _kept = Read(path).WithoutFolder(folder, stays);
                    var inside = file.Items.Where(each => each.Value == folder).Select(each => each.Key).ToList();
                    file.Vault.Refused.UnionWith(stays && file.Vault.Refused.Contains(folder) ? inside : []);
                    file.Vault.Refused.Remove(folder);
                    file.Folders.Remove(folder);
                    inside.ForEach(each => file.Items[each] = null);
                    Told.Add($"delete {folder} of {path} in keypaste, its never {(stays ? "kept" : "ended")}");
                    break;
                case 13:
                    Answer(path, file.Vault);
                    _kept = Read(path).With(new AccessSentence($"yes {item}", _agent, AccessActions.Read, new AccessPlace { Vault = file.Vault.Id, Item = item }, null, AccessRule.Allow));
                    file.Vault.Allowed.Add(item);
                    Told.Add($"allow {item} of {path}");
                    break;
                case 7 or 8:
                    _kept = Read(path).Sentences;
                    Told.Add($"read {path}");
                    break;
                case 9:
                    Answer(path, file.Vault);
                    _kept = Read(path).With(new AccessSentence("yes", _agent, AccessActions.Read, new AccessPlace { Vault = file.Vault.Id }, null, AccessRule.Allow));
                    file.Vault.IsAllowed = true;
                    Told.Add($"allow {path}");
                    break;
                case 10 or 11 when step.Kind == 10 || file.Folders.Contains(folder):
                    Answer(path, file.Vault);
                    var place = new AccessPlace { Vault = file.Vault.Id };
                    _kept = Read(path).With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read, step.Kind == 10 ? place with { Item = item } : place with { Folder = folder }, null, AccessRule.Block));
                    file.Vault.Refused.Add(step.Kind == 10 ? item : folder);
                    Told.Add($"refuse {(step.Kind == 10 ? item : folder)} of {path}");
                    break;
                default:
                    break;
            }
        }

        /// <summary>The person says which vault a file is, where keypaste asks.</summary>
        private void Answer(string path, Known vault)
        {
            var read = Read(path);

            if (read.MayBe.Count > 0)
            {
                var isKnown = vault.Id is not null && read.MayBe.Any(known => known.Id == vault.Id);

                foreach (var from in isKnown ? [] : _vaults.Where(each => each.Root == vault.Root && read.MayBe.Any(known => known.Id == each.Id)).ToList())
                {
                    vault.Refused.UnionWith(from.Refused);
                }

                _kept = isKnown ? read.Moved(vault.Id!) : read.Separate();
                read = Read(path);
                Told.Add($"say {path} is {(isKnown ? "that one" : "its own")}");
            }

            _kept = read.Sentences;
            vault.Id = read.Vault;
        }

        private string? Wrong(string path, ref int allowed, ref int refused)
        {
            if (!_files.TryGetValue(path, out var file))
            {
                return null;
            }

            var read = Read(path);
            var lineage = Lineage(file.Vault).ToList();
            var isOpen = read.MayBe.Count > 0;

            foreach (var (item, folder) in file.Items)
            {
                var answer = read.Request(_agent, AccessActions.Read, item, "KEY", new RuledType(FieldType.Secret))!.Decide(default).Answer;
                var isOwn = file.Vault.Allowed.Contains(item) && !isOpen;
                bool IsRefused(Known vault) => vault.Refused.Contains(item) || (folder is not null && vault.Refused.Contains(folder)) || vault.Refused.Any(each => _folders.Contains(each) && !file.Folders.Contains(each));
                (allowed, refused) = (allowed + (answer == AccessRule.Allow ? 1 : 0), refused + (answer == AccessRule.Block ? 1 : 0));

                if (answer == AccessRule.Allow && !isOwn && (!file.Vault.IsAllowed || IsRefused(file.Vault) || (isOpen && lineage.Exists(IsRefused))))
                {
                    return $"{item} of {path} is allowed";
                }

                if (answer != AccessRule.Block && !isOpen && !isOwn && (file.Vault.Refused.Contains(item) || (folder is not null && file.Vault.Refused.Contains(folder))))
                {
                    return $"{item} of {path} isn't refused";
                }

                if (answer != AccessRule.Allow && !isOpen && file.Vault.Id == read.Vault && (isOwn || (file.Vault.IsAllowed && !IsRefused(file.Vault))))
                {
                    return $"{item} of {path} isn't allowed";
                }
            }

            return null;
        }

        private static IEnumerable<Known> Lineage(Known vault)
        {
            for (var each = vault; each is not null; each = each.CopiedFrom)
            {
                yield return each;
            }
        }

        private Known New(Known? copiedFrom)
        {
            Known made = new(copiedFrom?.Root ?? $"root {_vaults.Count}", copiedFrom);
            _vaults.Add(made);
            return made;
        }

        /// <summary>Whether a path is where another copy of the vault was last known: nothing tells a file put there from that one.</summary>
        private bool IsSiblingsPath(string path, Known? vault, string? root = null) =>
            _kept.Vaults.Any(known => known.Key == path && known.Root == (vault?.Root ?? root) && known.Id != vault?.Id);

        private LinkedAccess Read(string path)
        {
            var file = _files[path];
            return new AccessMap(new KnownVault(AccessStatement.NewId(), path, file.Vault.Root, path), new ProjectMemberships([], () => []), file.Items.Select(item => new MappedItem(item.Key, new EntryName(string.Empty, item.Key), [], item.Value is null ? [] : [item.Value])), file.Folders.ToDictionary(folder => folder, folder => new MappedFolder(folder, []), StringComparer.Ordinal)).Follow(_kept);
        }
    }
}
