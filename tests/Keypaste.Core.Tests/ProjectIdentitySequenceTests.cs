using System.Globalization;
using KeePassLib;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Random runs of edits, merges and other apps' doings over two copies of one vault, from fixed seeds: whatever their order, an item is a
/// member only of a stage it was put in, a refusal goes on reaching an item where the person had put it while the file holds the ID, and no value or item is lost or doubled.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectIdentitySequenceTests : IDisposable
{
    private const string _password = EnvStoreTests.MasterPassword;
    private static readonly string[] _tags = ["env:shop", "env:shop:prod", "env:bank", "env:bank:prod", "env:mail"];

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-identity-runs-").FullName;
    private readonly ManualClock _clock = new();
    private readonly List<string> _steps = [];
    private readonly List<string> _titles = [];
    private readonly List<string> _values = [];
    private readonly HashSet<string> _new = [];

    // Each project of the name the person tagged a new item with, where more than one had it: the item asks until one is left.
    private readonly HashSet<(string Item, string Project, string Stage)> _offered = [];

    // Where each copy knows the person put each item in keypaste, and where one took it out again, after which a refusal need not reach it.
    private readonly Dictionary<string, HashSet<(string Item, string Project, string Stage)>> _put = [];
    private readonly Dictionary<string, HashSet<(string Item, string Project, string Stage)>> _taken = [];
    private int _files;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(11)]
    [InlineData(23)]
    [InlineData(47)]
    [InlineData(101)]
    [InlineData(4099)]
    [InlineData(65537)]
    [InlineData(7)]
    [InlineData(1009)]
    [InlineData(20261224)]
    [InlineData(31337)]
    [InlineData(500)]
    [InlineData(501)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    [InlineData(505)]
    [InlineData(506)]
    [InlineData(507)]
    [InlineData(508)]
    [InlineData(509)]
    [InlineData(510)]
    [InlineData(511)]
    [InlineData(512)]
    [InlineData(513)]
    [InlineData(514)]
    [InlineData(515)]
    [InlineData(516)]
    [InlineData(517)]
    [InlineData(518)]
    [InlineData(519)]
    [InlineData(520)]
    [InlineData(521)]
    [InlineData(522)]
    [InlineData(523)]
    [InlineData(524)]
    [InlineData(525)]
    [InlineData(526)]
    [InlineData(527)]
    [InlineData(528)]
    [InlineData(529)]
    [InlineData(530)]
    [InlineData(531)]
    [InlineData(532)]
    [InlineData(533)]
    [InlineData(534)]
    [InlineData(535)]
    [InlineData(536)]
    [InlineData(537)]
    [InlineData(538)]
    [InlineData(539)]
    [InlineData(540)]
    [InlineData(541)]
    [InlineData(542)]
    [InlineData(543)]
    [InlineData(544)]
    [InlineData(545)]
    [InlineData(546)]
    [InlineData(547)]
    [InlineData(548)]
    [InlineData(549)]
    [InlineData(550)]
    [InlineData(551)]
    [InlineData(552)]
    [InlineData(553)]
    [InlineData(554)]
    [InlineData(555)]
    [InlineData(556)]
    [InlineData(557)]
    [InlineData(558)]
    [InlineData(559)]
    [InlineData(560)]
    [InlineData(561)]
    [InlineData(562)]
    [InlineData(563)]
    [InlineData(564)]
    [InlineData(565)]
    [InlineData(566)]
    [InlineData(567)]
    [InlineData(568)]
    [InlineData(569)]
    [InlineData(570)]
    [InlineData(571)]
    [InlineData(572)]
    [InlineData(573)]
    [InlineData(574)]
    [InlineData(575)]
    [InlineData(576)]
    [InlineData(577)]
    [InlineData(578)]
    [InlineData(579)]
    [InlineData(580)]
    [InlineData(581)]
    [InlineData(582)]
    [InlineData(583)]
    [InlineData(584)]
    [InlineData(585)]
    [InlineData(586)]
    [InlineData(587)]
    [InlineData(588)]
    [InlineData(589)]
    [InlineData(590)]
    [InlineData(591)]
    [InlineData(592)]
    [InlineData(593)]
    [InlineData(594)]
    [InlineData(595)]
    [InlineData(596)]
    [InlineData(597)]
    [InlineData(598)]
    [InlineData(599)]
    [InlineData(600)]
    [InlineData(601)]
    [InlineData(602)]
    [InlineData(603)]
    [InlineData(604)]
    [InlineData(605)]
    [InlineData(606)]
    [InlineData(607)]
    [InlineData(608)]
    [InlineData(609)]
    [InlineData(610)]
    [InlineData(611)]
    [InlineData(612)]
    [InlineData(613)]
    [InlineData(614)]
    [InlineData(615)]
    [InlineData(616)]
    [InlineData(617)]
    [InlineData(618)]
    [InlineData(619)]
    [InlineData(620)]
    [InlineData(621)]
    [InlineData(622)]
    [InlineData(623)]
    [InlineData(624)]
    [InlineData(625)]
    [InlineData(626)]
    [InlineData(627)]
    [InlineData(628)]
    [InlineData(629)]
    [InlineData(630)]
    [InlineData(631)]
    [InlineData(632)]
    [InlineData(633)]
    [InlineData(634)]
    [InlineData(635)]
    [InlineData(636)]
    [InlineData(637)]
    [InlineData(638)]
    [InlineData(639)]
    [InlineData(640)]
    [InlineData(641)]
    [InlineData(642)]
    [InlineData(643)]
    [InlineData(644)]
    [InlineData(645)]
    [InlineData(646)]
    [InlineData(647)]
    [InlineData(648)]
    [InlineData(649)]
    [InlineData(650)]
    [InlineData(651)]
    [InlineData(652)]
    [InlineData(653)]
    [InlineData(654)]
    [InlineData(655)]
    [InlineData(656)]
    [InlineData(657)]
    [InlineData(658)]
    [InlineData(659)]
    [InlineData(660)]
    [InlineData(661)]
    [InlineData(662)]
    [InlineData(663)]
    [InlineData(664)]
    [InlineData(665)]
    [InlineData(666)]
    [InlineData(667)]
    [InlineData(668)]
    [InlineData(669)]
    [InlineData(670)]
    [InlineData(671)]
    [InlineData(672)]
    [InlineData(673)]
    [InlineData(674)]
    [InlineData(675)]
    [InlineData(676)]
    [InlineData(677)]
    [InlineData(678)]
    [InlineData(679)]
    [InlineData(680)]
    [InlineData(681)]
    [InlineData(682)]
    [InlineData(683)]
    [InlineData(684)]
    [InlineData(685)]
    [InlineData(686)]
    [InlineData(687)]
    [InlineData(688)]
    [InlineData(689)]
    [InlineData(690)]
    [InlineData(691)]
    [InlineData(692)]
    [InlineData(693)]
    [InlineData(694)]
    [InlineData(695)]
    [InlineData(696)]
    [InlineData(697)]
    [InlineData(698)]
    [InlineData(699)]
    public void Any_order_of_edits_and_merges_keeps_every_refusal_opens_no_project_and_loses_nothing(int seed)
    {
        // A fixed seed, so a run that fails fails again.
#pragma warning disable CA5394
        Random random = new(seed);
        string[] copies = [Path.Combine(_directory, "one.kdbx"), Path.Combine(_directory, "two.kdbx")];

        foreach (var copy in copies)
        {
            _put[copy] = [];
            _taken[copy] = [];
        }

        using (var vault = ClaimedVault.Create(copies[0], _password, _clock))
        {
            foreach (var tag in _tags)
            {
                Add(vault, tag);
            }

            vault.Save();
        }

        _put[copies[1]].UnionWith(_put[copies[0]]);

        ForeignEdit.InFile(copies[0], _password, database => database.HistoryMaxItems = -1);
        File.Copy(copies[0], copies[1]);

        for (var step = 0; step < 60; step++)
        {
            _clock.Advance(TimeSpan.FromSeconds(random.Next(2, 4000)));
            var copy = copies[random.Next(2)];
            var other = copy == copies[0] ? copies[1] : copies[0];
            var title = _titles[random.Next(_titles.Count)];
            var tag = _tags[random.Next(_tags.Length)];
            var whole = random.Next(2) == 0;

            switch (random.Next(14))
            {
                case 0:
                    Step($"add in {Name(copy)} {tag}");
                    InKeypaste(copy, vault => Add(vault, tag));
                    break;
                case 1:
                    Step($"tag in {Name(copy)} {title} {tag}");
                    InKeypaste(copy, vault => OnItem(vault, title, item => vault.AddTag(item, tag)));
                    break;
                case 2:
                    Step($"untag in {Name(copy)} {title} {tag}");
                    InKeypaste(copy, vault => OnItem(vault, title, item => Untag(vault, item, tag)));
                    break;
                case 3:
                    Step($"value in {Name(copy)} {title}");
                    InKeypaste(copy, vault => OnItem(vault, title, item => vault.SetFields(item, [new FieldWrite("API_KEY", Value(), Protect: true)])));
                    break;
                case 4:
                    var (from, to) = whole ? ("shop", "store") : ("store", "shop");
                    Step($"rename in {Name(copy)} {from}");
                    InKeypaste(copy, vault => ProjectRename.Preview(vault, from, to).TryApply(vault, out _));
                    break;
                case 5:
                    Step($"retag elsewhere in {Name(copy)} {title} {tag}");
                    Elsewhere(copy, title, entry => KeePassXcModel.Edit(entry, Now, whole, edited => edited.Tags = [tag]));
                    break;
                case 6:
                    Step($"wipe elsewhere in {Name(copy)} {title}");
                    Elsewhere(copy, title, entry => KeePassXcModel.Edit(entry, Now, whole, KeePassXcModel.Wipe));
                    break;
                case 7:
                    Step($"restore elsewhere in {Name(copy)} {title} {whole}");
                    Elsewhere(copy, title, entry =>
                    {
                        if (entry.History.UCount > 0)
                        {
                            KeePassXcModel.Restore(entry, random.Next((int)entry.History.UCount), Now, whole);
                        }
                    });
                    break;
                case 8:
                    Step($"clone elsewhere in {Name(copy)} {title}");
                    Elsewhere(copy, title, entry =>
                    {
                        _titles.Add(string.Create(CultureInfo.InvariantCulture, $"item-{_titles.Count}"));

                        // With its hidden data wiped before, a copy is what any new item another app tags is, and joins as one.
                        if (entry.CustomData.Count == 0)
                        {
                            _new.Add(_titles[^1]);
                        }

                        KeePassXcModel.Clone(entry, _titles[^1], Now);
                    });
                    break;
                case 9:
                    Step($"lose the records in {Name(copy)}");
                    ForeignEdit.InFile(copy, _password, database =>
                    {
                        foreach (var record in database.RootGroup.GetEntries(true).Where(entry => entry.ParentGroup.Name == "projects").ToList())
                        {
                            record.ParentGroup.Entries.Remove(record);
                        }
                    });
                    break;
                case 10:
                    Step($"delete in {Name(copy)} {tag}");
                    InKeypaste(copy, vault => Delete(vault, ProjectTag.Read(tag).Project!));
                    break;
                case 11:
                    Step($"put back in {Name(copy)}");
                    InKeypaste(copy, vault =>
                    {
                        foreach (var recycled in vault.ReadRecycled())
                        {
                            vault.RestoreRecycled(recycled.Id);
                        }
                    });
                    break;
                case 12:
                    Step($"merge elsewhere {Name(other)} into {Name(copy)}");
                    KeePassXcModel.Merge(copy, other, _password);
                    Learn(copy, other);
                    break;
                default:
                    Step($"merge {Name(other)} into {Name(copy)}");
                    Merge(copy, other);
                    break;
            }

            InKeypaste(copy, Check);
        }

        Merge(copies[0], copies[1]);
        InKeypaste(copies[0], Check);

        var titles = ForeignEdit.Read(copies[0], _password, database => database.RootGroup.GetEntries(true)
            .Where(entry => entry.ParentGroup.Name != "projects").Select(entry => entry.Strings.ReadSafe(PwDefs.TitleField)).Order(StringComparer.Ordinal).ToList());
        Assert.True(_titles.Order(StringComparer.Ordinal).SequenceEqual(titles, StringComparer.Ordinal), Shown($"items were lost or doubled, leaving {string.Join(' ', titles)}"));

        var held = ForeignEdit.Read(copies[0], _password, database => database.RootGroup.GetEntries(true)
            .SelectMany(entry => entry.History.Append(entry)).SelectMany(entry => entry.Strings).Select(field => field.Value.ReadString()).ToHashSet(StringComparer.Ordinal));
        Assert.True(_values.TrueForAll(held.Contains), Shown("a value was lost"));
#pragma warning restore CA5394
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private void Check(Vault vault)
    {
        var memberships = ProjectMemberships.Read(vault);
        var items = vault.ReadEntries().ToDictionary(entry => entry.Uuid!, entry => entry.Title, StringComparer.OrdinalIgnoreCase);

        bool IsOne(string id, string other) => memberships.Places.KeyOf(id) == memberships.Places.KeyOf(other);

        foreach (var (item, title) in items)
        {
            foreach (var place in memberships.PlacesOf(item).Where(place => place is { Membership: StageMembership.Member, ProjectId: not null, StageId: not null }))
            {
                Assert.True(_new.Contains(title) || _put.Values.Append(_offered).Any(known => known.Any(put => put.Item == item && IsOne(put.Project, place.ProjectId!) && IsOne(put.Stage, place.StageId!))), Shown($"{title} joined {place.Project}/{place.Stage} ({place.ProjectId}/{place.StageId}), where nobody put it", vault, item));
            }
        }

        var ids = ForeignEdit.Read(vault.Path, _password, database => database.RootGroup.GetEntries(true).SelectMany(entry => entry.History.Append(entry))
            .SelectMany(entry => entry.CustomData.Select(item => item.Value).Concat(entry.Strings.Select(field => field.Value.ReadString()))).ToList());

        var own = ForeignEdit.Read(vault.Path, _password, database => database.RootGroup.GetEntries(true).ToLookup(
            entry => entry.Uuid.ToHexString(),
            entry => string.Join(' ', entry.History.Append(entry).Select(version => version.CustomData.Get("keypaste.identity"))),
            StringComparer.OrdinalIgnoreCase));

        foreach (var put in _put[vault.Path].Except(_taken[vault.Path]).Where(put => items.ContainsKey(put.Item)))
        {
            // An ID no byte of the file holds any longer is known to nobody, and then no lasting yes is followed either.
            var isLost = !ids.Any(text => text.Contains(put.Stage, StringComparison.Ordinal));

            // With its record lost after a rename, and the item's own links too, nothing ties the old name to the ID: the item then asks everywhere.
            var isForgotten = _steps.Exists(step => step.StartsWith("lose", StringComparison.Ordinal)) && _steps.Exists(step => step.StartsWith("rename", StringComparison.Ordinal))
                && !own[put.Item].Any(text => text.Contains(put.Stage, StringComparison.Ordinal))
                && memberships.PlacesOf(put.Item).All(place => place.Membership != StageMembership.Member);
            Assert.True(isForgotten || (isLost ? !memberships.Knows(put.Stage) : memberships.Of(put.Item, put.Project, put.Stage) != StageMembership.NotIn), Shown($"a refusal no longer reaches {items[put.Item]} in {put.Project}/{put.Stage}", vault, put.Item));
        }
    }

    /// <summary>The problem, what the file holds of the item and of the projects, and the last steps.</summary>
    private string Shown(string problem, Vault vault, string item)
    {
        var held = ForeignEdit.Read(vault.Path, _password, database => database.RootGroup.GetEntries(true)
            .Where(entry => entry.ParentGroup.Name == "projects" || string.Equals(entry.Uuid.ToHexString(), item, StringComparison.OrdinalIgnoreCase))
            .SelectMany(entry => entry.ParentGroup.Name == "projects"
                ? [string.Join(' ', entry.Strings.Where(field => field.Key.StartsWith("keypaste.", StringComparison.Ordinal)).Select(field => $"{field.Key}={field.Value.ReadString()}"))]
                : entry.History.Append(entry).Select(version => $"{string.Join(',', version.Tags)} {version.CustomData.Get("keypaste.identity")}"))
            .ToList());
        return Shown($"{problem}; the file holds {string.Join(" | ", held)}");
    }

    private void InKeypaste(string path, Action<Vault> work)
    {
        using var vault = ClaimedVault.Open(path, _password, _clock);
        work(vault);

        if (work != Check)
        {
            vault.Save();
        }
    }

    private void Add(Vault vault, string tag)
    {
        var title = string.Create(CultureInfo.InvariantCulture, $"item-{_titles.Count}");
        _titles.Add(title);
        vault.AddEntry(new VaultEntry { GroupPath = "logins", Title = title, Password = Value() });
        OnItem(vault, title, item => vault.AddTag(item, tag));

        var uuid = vault.EntryUuid(new EntryName("logins", title))!;
        _offered.UnionWith(ProjectMemberships.Read(vault).PlacesOf(uuid).Where(place => place is { ProjectId: not null, StageId: not null }).Select(place => (uuid, place.ProjectId!, place.StageId!)));
    }

    /// <summary>One edit of one item, and where it put the item, which only the edited item may gain.</summary>
    private void OnItem(Vault vault, string title, Action<EntryName> edit)
    {
        EntryName item = new("logins", title);

        if (vault.Find(item) is not { Uuid: { } uuid })
        {
            return;
        }

        var before = ProjectMemberships.Read(vault);
        edit(item);
        var memberships = ProjectMemberships.Read(vault);

        // A project just given its ID has the items its name is on as first members.
        foreach (var other in vault.ReadEntries())
        {
            _put[vault.Path].UnionWith(memberships.PlacesOf(other.Uuid!)
                .Where(place => place is { Membership: StageMembership.Member, ProjectId: not null, StageId: not null } && !before.Knows(place.ProjectId))
                .Select(place => (other.Uuid!, place.ProjectId!, place.StageId!)));
        }

        foreach (var place in memberships.PlacesOf(uuid).Where(place => place is { Membership: StageMembership.Member, ProjectId: not null, StageId: not null }))
        {
            _put[vault.Path].Add((uuid, place.ProjectId!, place.StageId!));
            _taken[vault.Path].Remove((uuid, place.ProjectId!, place.StageId!));
        }
    }

    private void Untag(Vault vault, EntryName item, string tag)
    {
        var uuid = vault.EntryUuid(item)!;
        var before = _put[vault.Path].Where(put => put.Item == uuid).ToList();

        if (vault.RemoveTags(item, [tag]))
        {
            var memberships = ProjectMemberships.Read(vault);
            _taken[vault.Path].UnionWith(before.Where(put => memberships.Of(put.Item, put.Project, put.Stage) == StageMembership.NotIn));
        }
    }

    /// <summary>Deletes a project, which untags the items it doesn't own, so a refusal by it need not reach them after.</summary>
    private void Delete(Vault vault, string project)
    {
        ProjectDeletion.Preview(vault, project).TryApply(vault, out _);
        var memberships = ProjectMemberships.Read(vault);
        _taken[vault.Path].UnionWith(_put[vault.Path].Where(put => memberships.Of(put.Item, put.Project, put.Stage) == StageMembership.NotIn));
    }

    private static void Elsewhere(string path, string title, Action<PwEntry> edit) =>
        ForeignEdit.InFile(path, _password, database =>
        {
            if (database.RootGroup.GetEntries(true).FirstOrDefault(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == title) is { } entry)
            {
                edit(entry);
            }
        });

    private void Merge(string into, string from)
    {
        var copy = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"copy-{++_files}.kdbx"));
        File.Copy(from, copy);
        using var vault = ClaimedVault.Open(into, _password, _clock);
        var merged = vault.MergeConflictedCopy(copy, save: true);
        Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, Shown(merged.Reason));
        Learn(into, from);
    }

    private void Learn(string into, string from)
    {
        _put[into].UnionWith(_put[from]);
        _taken[into].UnionWith(_taken[from]);
    }

    private string Value()
    {
        _values.Add(string.Create(CultureInfo.InvariantCulture, $"run-sentinel-{_values.Count}"));
        return _values[^1];
    }

    private void Step(string step) => _steps.Add(step);

    private string Shown(string problem) => $"{problem} after: {string.Join("; ", Enumerable.Reverse(_steps))}";

    private static string Name(string path) => Path.GetFileNameWithoutExtension(path);
}
