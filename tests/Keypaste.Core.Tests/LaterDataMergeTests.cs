using System.Text.Json.Nodes;
using KeePassLib;
using KeePassLib.Security;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Two copies of a vault that a later keypaste and this one changed apart merge to one result whichever is merged into which, with what each
/// alone added, changed or removed of the data this version doesn't know, and with nothing back that a copy deleted.
/// </summary>
[Trait("Level", "Integration")]
public sealed class LaterDataMergeTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _layoutKey = "keypaste.fields";
    private const string _linksKey = "keypaste.identity";
    private const string _doomed = "doomed";

    private static readonly string[] _titles = ["stripe", "github", "aws"];
    private static readonly string[] _keys = ["keypaste.later-a", "keypaste.later-b"];

    // The places a later keypaste can add a part to: an item, a field's record, a link, a stage, and in place of a type this version knows.
    private const string _data = "data";
    private const string _field = "field";
    private const string _link = "link";
    private const string _stage = "stage";
    private const string _type = "type";
    private const string _record = "the project's record";
    private static readonly string[] _parts = ["part-a", "part-b"];

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-later-merge-").FullName;
    private readonly ManualClock _clock = new();
    private readonly List<string> _steps = [];
    private readonly List<VaultMergeReport> _reports = [];

    public LaterDataMergeTests()
    {
        using var vault = ClaimedVault.Create(One, _master, _clock);

        foreach (var title in _titles.Append(_doomed))
        {
            vault.CreateEntry(
                new VaultEntry { Title = title, Username = "sam" },
                [new FieldWrite("Phrase", "made up words", Type: FieldType.Secret), new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text)],
                ["env:shop"]);
        }

        vault.Save();
        _clock.Advance(TimeSpan.FromMinutes(1));

        // A version both copies hold, with some unknown data in each place there is one, and a later change both share, so a deletion after it has seen everything.
        ForeignEdit.Apply(One, _master, _titles[0], Now, entry =>
        {
            entry.CustomData.Set(_keys[0], "at first");
            Put(entry, _field, _parts[0], "at first");
            Put(entry, _link, _parts[0], "at first");
        });
        _clock.Advance(TimeSpan.FromMinutes(1));
        ForeignEdit.InFile(One, _master, database => Put(RecordIn(database), _stage, _parts[0], "at first"));
    }

    private string One => Path.Combine(_directory, "vault.kdbx");

    private string Two => Path.Combine(_directory, "two.kdbx");

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    public static TheoryData<int> Seeds() => [.. Enumerable.Range(1, 60)];

    /// <summary>
    /// Compared with a plain model of what should be there: of each part, what only one copy changed or removed since the copies parted, and
    /// the later copy's where both did, a type going with the value it was given for.
    /// </summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public void Any_two_histories_merge_to_one_result_in_either_order_with_all_that_only_one_changed(int seed)
    {
        // A fixed seed, so a run that fails fails again.
#pragma warning disable CA5394
        Random random = new(seed);
        File.Copy(One, Two);
        Dictionary<string, History> copies = new(StringComparer.Ordinal) { [One] = new(), [Two] = new() };
        var before = Cells(One);
        var added = new HashSet<string>(StringComparer.Ordinal);

        for (var step = 0; step < 14; step++)
        {
            _clock.Advance(TimeSpan.FromSeconds(random.Next(1, 500)));
            var copy = random.Next(2) == 0 ? One : Two;
            var title = _titles[random.Next(_titles.Length)];
            var part = random.Next(2);
            var value = random.Next(3) == 0 ? null : $"value-{step}";
            var what = random.Next(12);
            _steps.Add($"{Path.GetFileNameWithoutExtension(copy)} {title} {what} {part} {value}");

            switch (what)
            {
                case 0 or 1:
                    Part(_data, _keys[part]);
                    break;
                case 2 or 3:
                    Part(_field, _parts[part]);
                    break;
                case 4 or 5:
                    Part(_link, _parts[part]);
                    break;
                case 6:
                    Part(_type, string.Empty, $"seed-{step}");
                    break;
                case 7:
                    title = _record;
                    InRecord(copy, record => Put(record, _stage, _parts[part], value));
                    Said(_stage, _parts[part], value);
                    break;
                case 8:
                    InKeypaste(copy, vault => vault.EditItem(Item(title), new ItemEdit { Username = $"user-{step}" }));
                    Said();
                    break;
                case 9:
                    InKeypaste(copy, vault => vault.EditItem(Item(title), new ItemEdit { Fields = [new FieldEdit("Phrase", "Phrase", $"words {step}")] }));
                    Said();
                    copies[copy].NewPhrase.Add(title);
                    break;
                case 10:
                    InKeePassXc(copy, title, entry => entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, $"user-{step}")));
                    Said();
                    break;
                default:
                    // Written without a new date, as a mark on an item is, and on the root group, which keeps no history.
                    ForeignEdit.InFile(copy, _master, database =>
                    {
                        ItemIn(database, title).CustomData.Set($"keypaste.mark-{step}", "set");
                        database.RootGroup.CustomData.Set($"keypaste.root-{step}", "set");
                        database.RootGroup.LastModificationTime = Now;
                    });
                    added.Add($"{title} keypaste.mark-{step}=set");
                    added.Add($"root keypaste.root-{step}=set");
                    break;
            }

            void Part(string place, string name, string? given = null)
            {
                Later(copy, title, entry => Put(entry, place, name, given ?? value));
                Said(place, name, given ?? value);
            }

            void Said(string? place = null, string? name = null, string? given = null)
            {
                if (place is not null)
                {
                    copies[copy].Changed[(title, place, name!)] = given;
                }

                copies[copy].Edited[title] = Now;
            }
        }
#pragma warning restore CA5394

        Delete(One, _doomed);

        var (first, second) = MergedBothWays();

        Assert.True(first.SequenceEqual(second), $"{string.Join('\n', _steps)}\n--- one way\n{string.Join('\n', first.Except(second))}\n--- the other\n{string.Join('\n', second.Except(first))}");
        Assert.All(added, line => Assert.Contains(line, first));
        Assert.DoesNotContain(first, line => line.StartsWith(_doomed, StringComparison.Ordinal));

        var merged = Cells(Path.Combine(_directory, "one-way", "vault.kdbx"));
        var wrong = before.Keys.Union(copies[One].Changed.Keys).Union(copies[Two].Changed.Keys)
            .Select(cell => (Cell: cell, Expected: Expected(cell), Held: merged.GetValueOrDefault(cell)))
            .Where(each => each.Expected != each.Held)
            .Select(each => $"{each.Cell}: expected {each.Expected ?? "none"}, held {each.Held ?? "none"}");
        Assert.True(!wrong.Any(), $"{string.Join('\n', _steps)}\n--- {string.Join('\n', wrong)}");

        string? Expected((string Title, string Place, string Name) cell)
        {
            var (one, two) = (copies[One], copies[Two]);
            var shared = before.GetValueOrDefault(cell);

            if (!one.Edited.TryGetValue(cell.Title, out var oneAt) || !two.Edited.TryGetValue(cell.Title, out var twoAt))
            {
                return (one.Edited.ContainsKey(cell.Title) ? one : two).Changed.GetValueOrDefault(cell, shared);
            }

            var (later, earlier) = oneAt > twoAt ? (one, two) : (two, one);
            var (last, other) = (later.Changed.GetValueOrDefault(cell, shared), earlier.Changed.GetValueOrDefault(cell, shared));

            // A type goes with the value it was given for where only the earlier copy changed that.
            return cell.Place == _type && earlier.NewPhrase.Contains(cell.Title) && !later.NewPhrase.Contains(cell.Title) && other != shared ? other
                : last == shared ? other : last;
        }
    }

    /// <summary>One copy's edits of each item since the copies parted, as the model keeps them.</summary>
    private sealed class History
    {
        internal Dictionary<(string Title, string Place, string Name), string?> Changed { get; } = [];

        internal Dictionary<string, DateTime> Edited { get; } = new(StringComparer.Ordinal);

        internal HashSet<string> NewPhrase { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>The later copy only added to a field's record, and the other gave the field a value: each keeps its change.</summary>
    [Theory]
    [InlineData("added")]
    [InlineData(null)]
    public void A_part_changed_on_a_fields_record_stays_beside_the_value_the_other_copy_gave_it(string? part)
    {
        File.Copy(One, Two);
        InKeypaste(One, vault => vault.EditItem(Item(_titles[0]), new ItemEdit { Fields = [new FieldEdit("Phrase", "Phrase", "other words")] }));
        Later(Two, _titles[0], entry => Put(entry, _field, _parts[0], part));

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Contains($"{_titles[0]} Phrase=other words", first);
        Assert.Equal(part, Held(_titles[0], _field, _parts[0]));
    }

    /// <summary>KeePassXC keeps the version both share without hidden data; the other copy's own record of it still tells what changed.</summary>
    [Fact]
    public void A_type_one_copy_changed_stays_when_keepassxc_kept_the_version_both_share_without_it()
    {
        File.Copy(One, Two);
        Later(One, _titles[0], entry => Put(entry, _type, string.Empty, "seed-phrase"));
        InKeePassXc(Two, _titles[0], entry => entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, "kim")));

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Contains($"{_titles[0]} UserName=kim", first);
        Assert.Equal("seed-phrase", Held(_titles[0], _type, string.Empty));
    }

    [Theory]
    [InlineData(_data)]
    [InlineData(_field)]
    [InlineData(_link)]
    [InlineData(_stage)]
    public void A_later_removal_wins_over_an_earlier_change(string place)
    {
        File.Copy(One, Two);
        var name = place == _data ? _keys[0] : _parts[0];
        Change(One, "earlier");
        Change(Two, null);

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Null(Held(place == _stage ? _record : _titles[0], place, name));

        void Change(string copy, string? value) => InPlace(copy, place, entry => Put(entry, place, name, value));
    }

    /// <summary>Of two changes the later one stays, however the two are spelled, and what one copy took away stays away beside the other's edit.</summary>
    [Theory]
    [InlineData("z", "a", "a")]
    [InlineData("a", "z", "z")]
    [InlineData(null, "at first", null)]
    [InlineData("at first", null, null)]
    public void A_links_part_follows_the_copy_that_changed_it_last(string? earlier, string? later, string? expected)
    {
        File.Copy(One, Two);
        Change(One, earlier);
        Change(Two, later);

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Equal(expected, Held(_titles[0], _link, _parts[0]));

        void Change(string copy, string? value) => Later(copy, _titles[0], entry =>
        {
            Put(entry, _link, _parts[0], value);
            entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, value ?? "none"));
        });
    }

    /// <summary>The person's own fields may have the names a project's record uses; one is the later copy's whole, never joined as a record is.</summary>
    [Fact]
    public void An_items_own_field_with_the_name_of_a_records_is_never_joined_as_one()
    {
        ForeignEdit.InFile(One, _master, database =>
        {
            ItemIn(database, _titles[0]).Strings.Set("keypaste.project", new ProtectedString(false, "mine"));
            ItemIn(database, _titles[0]).Strings.Set("keypaste.stages", new ProtectedString(false, """[{"id":"a"},"mine"]"""));
        });
        File.Copy(One, Two);
        Later(One, _titles[0], entry => entry.Strings.Set("keypaste.stages", new ProtectedString(false, """[{"id":"a","one":1},"mine"]""")));
        Later(Two, _titles[0], entry => entry.Strings.Set("keypaste.stages", new ProtectedString(false, """[{"id":"a","two":2},"mine"]""")));

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Contains($"{_titles[0]} keypaste.stages={"""[{"id":"a","two":2},"mine"]"""}", first);
    }

    /// <summary>A private key one copy put in a field stays one where the other gave the field a type this version doesn't know, whichever came later.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_unknown_type_never_takes_the_place_of_a_stricter_one(bool unknownIsLater)
    {
        const string key = "-----BEGIN PRIVATE KEY-----\nTUFERSBVUA==\n-----END PRIVATE KEY-----\n";
        File.Copy(One, Two);

        if (!unknownIsLater)
        {
            Unknown();
        }

        InKeypaste(Two, vault => vault.EditItem(Item(_titles[0]), new ItemEdit { Fields = [new FieldEdit("Phrase", "Phrase", key, Type: FieldType.PrivateKey)] }));

        if (unknownIsLater)
        {
            Unknown();
        }

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Equal("private-key", Held(_titles[0], _type, string.Empty));

        void Unknown() => Later(One, _titles[0], entry => Put(entry, _type, string.Empty, "seed-phrase"));
    }

    /// <summary>A merge of two copies that are the same leaves every byte of every record, known or not.</summary>
    [Fact]
    public void Two_equal_copies_merge_to_what_they_were_every_time()
    {
        Later(One, _titles[0], entry =>
        {
            Set(entry, _linksKey, "\"n\":", "\"later\":\"kept\",\"n\":");
            entry.CustomData.Set("keypaste.typed-for", """{"Phrase":{"agents":["a"]}}""");
            entry.CustomData.Set("keypaste.kind", "passport");
        });
        InRecord(One, record => record.Strings.Set("keypaste.later", new ProtectedString(false, "kept")));
        InRoot(One, root => root.CustomData.Set("keypaste.later", "kept"));
        InKeypaste(One, vault => vault.WriteSmartGroups([new SmartGroup("one", "Mine", [new SmartCondition(SmartRule.TagIs, "a")])]));
        File.Copy(One, Two);
        var before = State(One);

        var once = Merge(One, Two, "once", VaultMergeSaveOutcome.Updated);
        var twice = Merge(once, Two, "twice", VaultMergeSaveOutcome.Updated);

        Assert.Equal(before, State(once));
        Assert.Equal(before, State(twice));
        Assert.All(_reports, report => Assert.False(report.TookFromOpenCopy));
    }

    private const string _privateKey = "-----BEGIN PRIVATE KEY-----\nTUFERSBVUA==\n-----END PRIVATE KEY-----\n";

    /// <summary>A type somebody picked was picked for the value they saw, so a private key the other copy put there keeps its own.</summary>
    [Theory]
    [InlineData("note", true)]
    [InlineData("note", false)]
    [InlineData("private-key", true)]
    [InlineData("private-key", false)]
    public void A_private_key_stays_one_beside_a_type_picked_for_the_value_before_it(string before, bool pickIsLater)
    {
        ForeignEdit.InFile(One, _master, database => Put(ItemIn(database, _titles[0]), _type, string.Empty, before));
        File.Copy(One, Two);

        if (!pickIsLater)
        {
            Pick(One, FieldType.Secret);
        }

        InKeypaste(Two, vault => vault.EditItem(Item(_titles[0]), new ItemEdit { Fields = [new FieldEdit("Phrase", "Phrase", _privateKey, Type: FieldType.PrivateKey)] }));

        if (pickIsLater)
        {
            Pick(One, FieldType.Secret);
        }

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Equal("private-key", Held(_titles[0], _type, string.Empty));
    }

    /// <summary>A looser type picked for the very value counts, whether the other copy left the type alone or picked one before.</summary>
    [Theory]
    [InlineData("private-key", false)]
    [InlineData("secret", true)]
    public void A_later_pick_for_the_same_value_counts_though_it_is_looser(string before, bool otherPicks)
    {
        ForeignEdit.InFile(One, _master, database => Put(ItemIn(database, _titles[0]), _type, string.Empty, before));
        File.Copy(One, Two);

        if (otherPicks)
        {
            Pick(One, FieldType.PrivateKey);
            Pick(Two, FieldType.OneTimeCode);
        }
        else
        {
            InKeypaste(One, vault => vault.EditItem(Item(_titles[0]), new ItemEdit { Username = "kim" }));
        }

        Pick(Two, FieldType.Secret);

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Equal("secret", Held(_titles[0], _type, string.Empty));
    }

    /// <summary>KeePassXC kept the shared version without its data in both copies; the versions after it still show that one copy alone changed the type.</summary>
    [Fact]
    public void A_stricter_type_stays_when_only_the_versions_after_the_shared_one_tell_of_it()
    {
        File.Copy(One, Two);
        InKeePassXc(One, _titles[0], entry => entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, "kim")));
        InKeePassXc(Two, _titles[0], entry => entry.Strings.Set(PwDefs.UrlField, new ProtectedString(false, "https://example.com")));
        Pick(One, FieldType.PrivateKey);
        Later(Two, _titles[0], entry => entry.Strings.Set(PwDefs.NotesField, new ProtectedString(false, "later")));

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Equal("private-key", Held(_titles[0], _type, string.Empty));
    }

    /// <summary>With no version in both copies nothing tells which type came first, so the stricter stays with the value both hold.</summary>
    [Theory]
    [InlineData("seed-phrase")]
    [InlineData("secret")]
    public void A_stricter_type_stays_when_the_copies_share_no_version(string looser)
    {
        File.Copy(One, Two);
        Without(One, "private-key", "sam");
        Without(Two, looser, "kim");

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Contains($"{_titles[0]} UserName=kim", first);
        Assert.Equal("private-key", Held(_titles[0], _type, string.Empty));
        Assert.All(_reports, report => Assert.Equal([_titles[0]], report.Conflicts.Select(conflict => conflict.Item.Title)));

        void Without(string path, string type, string user) => Later(path, _titles[0], entry =>
        {
            Put(entry, _type, string.Empty, type);
            entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, user));
            entry.History.Clear();
        });
    }

    /// <summary>A field stored as a reference whose value is none reads as what that value is, and a type picked for the reference before it is no reason to give the value out.</summary>
    [Theory]
    [InlineData(_privateKey, FieldType.PrivateKey, "secret", true)]
    [InlineData(_privateKey, FieldType.PrivateKey, "secret", false)]
    [InlineData(_privateKey, FieldType.PrivateKey, "seed-phrase", true)]
    [InlineData(_privateKey, FieldType.PrivateKey, "seed-phrase", false)]
    [InlineData("otpauth://totp/a?secret=JBSWY3DPEHPK3PXP", FieldType.OneTimeCode, "secret", true)]
    [InlineData("otpauth://totp/a?secret=JBSWY3DPEHPK3PXP", FieldType.OneTimeCode, "secret", false)]
    public void A_value_typed_over_a_reference_keeps_the_type_it_reads_as(string value, FieldType reads, string picked, bool pickIsLater)
    {
        ForeignEdit.InFile(One, _master, database =>
        {
            ItemIn(database, _titles[0]).Strings.Set("Phrase", new ProtectedString(true, "{REF:P@I:00112233445566778899AABBCCDDEEFF}"));
            Put(ItemIn(database, _titles[0]), _type, string.Empty, "reference");
        });
        File.Copy(One, Two);

        if (!pickIsLater)
        {
            Later(One, _titles[0], entry => Put(entry, _type, string.Empty, picked));
        }

        _clock.Advance(TimeSpan.FromSeconds(10));
        InKeypaste(Two, vault => vault.EditItem(Item(_titles[0]), new ItemEdit { Fields = [new FieldEdit("Phrase", "Phrase", value)] }));

        if (pickIsLater)
        {
            Later(One, _titles[0], entry => Put(entry, _type, string.Empty, picked));
        }

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        using var merged = ClaimedVault.Open(Path.Combine(_directory, "one-way", "vault.kdbx"), _master, _clock);
        Assert.Equal(reads, merged.Fields(Item(_titles[0]))!.Single(field => field.Name == "Phrase").Type);
    }

    private void Pick(string path, FieldType type)
    {
        _clock.Advance(TimeSpan.FromSeconds(10));
        InKeypaste(path, vault => vault.EditItem(Item(_titles[0]), new ItemEdit { Fields = [new FieldEdit("Phrase", "Phrase", Type: type)] }));
    }

    /// <summary>What a later keypaste added to the pick of which item answers for a variable stays while the pick does.</summary>
    [Fact]
    public void A_part_of_a_pick_stays_when_the_other_copy_changed_the_record_later()
    {
        ForeignEdit.InFile(One, _master, database =>
        {
            var record = RecordIn(database);
            var stage = JsonNode.Parse(record.Strings.ReadSafe("keypaste.stages"))![0]!["id"]!.GetValue<string>();
            record.Strings.Set("keypaste.picks", new ProtectedString(false, $$"""[{"stage":"{{stage}}","variable":"{{stage}}","at":"2026-12-01T00:00:00Z"}]"""));
        });
        File.Copy(One, Two);
        InRecord(One, record => record.Strings.Set("keypaste.picks", new ProtectedString(false, record.Strings.ReadSafe("keypaste.picks").Replace("\"at\":", "\"why\":\"kept\",\"at\":", StringComparison.Ordinal))));
        InRecord(Two, record => Put(record, _stage, _parts[1], "added"));

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Contains(first, line => line.Contains("keypaste.picks=", StringComparison.Ordinal) && line.Contains("\"why\":\"kept\"", StringComparison.Ordinal));
        Assert.Equal("added", Held(_record, _stage, _parts[1]));
    }

    [Fact]
    public void Unknown_data_one_copy_removed_stays_removed_and_what_the_other_changed_stays()
    {
        File.Copy(One, Two);
        Later(One, _titles[0], entry => entry.CustomData.Remove(_keys[0]));
        Later(Two, _titles[0], entry => entry.CustomData.Set(_keys[1], "added"));

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.DoesNotContain(first, line => line.Contains(_keys[0], StringComparison.Ordinal));
        Assert.Contains($"{_titles[0]} {_keys[1]}=added", first);
    }

    /// <summary>The same while a vault is open here and a later keypaste saves it: what it added, changed and removed holds beside this one's edit.</summary>
    [Fact]
    public void What_a_later_version_saved_meanwhile_stays_beside_an_open_vaults_edit()
    {
        ForeignEdit.InFile(One, _master, database => database.RootGroup.CustomData.Set("keypaste.root-gone", "before"));
        using var open = ClaimedVault.Open(One, _master, _clock);
        _clock.Advance(TimeSpan.FromSeconds(10));
        open.EditItem(Item(_titles[0]), new ItemEdit { Username = "kim" });
        open.WriteSmartGroups([new SmartGroup("one", "Mine", [new SmartCondition(SmartRule.TagIs, "a")])]);
        Later(One, _titles[0], entry =>
        {
            entry.CustomData.Remove(_keys[0]);
            entry.CustomData.Set(_keys[1], "added");
        });
        ForeignEdit.InFile(One, _master, database =>
        {
            database.RootGroup.CustomData.Remove("keypaste.root-gone");
            database.RootGroup.CustomData.Set("keypaste.root-new", "added");
        });

        var merged = open.MergeAnotherSave();
        merged.Copy?.Dispose();

        Assert.Equal(VaultMergeSaveOutcome.Saved, merged.Outcome);
        var state = State(One);
        Assert.Contains($"{_titles[0]} UserName=kim", state);
        Assert.Contains($"{_titles[0]} {_keys[1]}=added", state);
        Assert.Contains("root keypaste.root-new=added", state);
        Assert.DoesNotContain(state, line => line.Contains("root-gone", StringComparison.Ordinal) || line.StartsWith($"{_titles[0]} {_keys[0]}=", StringComparison.Ordinal));
        Assert.Contains(state, line => line.StartsWith("root keypaste.smart-groups=", StringComparison.Ordinal));
    }

    /// <summary>Both copies changed one value: the later change is the item's, and the other is in its history.</summary>
    [Fact]
    public void Of_two_changes_of_one_value_the_later_stays_in_either_order()
    {
        File.Copy(One, Two);
        Later(Two, _titles[0], entry => entry.CustomData.Set(_keys[0], "earlier change"));
        Later(One, _titles[0], entry => entry.CustomData.Set(_keys[0], "later change"));

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Contains($"{_titles[0]} {_keys[0]}=later change", first);
        Assert.All(["one-way", "other-way"], way => Assert.Contains("earlier change", ForeignEdit.Read<IReadOnlyList<string?>>(
            Path.Combine(_directory, way, "vault.kdbx"), _master, database => [.. ItemIn(database, _titles[0]).History.Select(version => version.CustomData.Get(_keys[0]))])));
    }

    [Fact]
    public void Unknown_parts_of_a_field_a_link_and_a_stage_stay_from_both_copies_in_either_order()
    {
        File.Copy(One, Two);
        Later(One, _titles[0], entry =>
        {
            Set(entry, _layoutKey, "\"name\":\"Phrase\"", "\"name\":\"Phrase\",\"hint\":\"one\"");
            Set(entry, _linksKey, "\"n\":1", "\"n\":1,\"note\":\"one\"");
        });
        Later(Two, _titles[0], entry =>
        {
            Set(entry, _layoutKey, "\"name\":\"Phrase\"", "\"name\":\"Phrase\",\"shape\":\"two\"");
            Set(entry, _linksKey, "\"tag\":", "\"until\":\"two\",\"tag\":");
        });
        InRecord(One, record => Put(record, _stage, "colour", "one"));
        InRecord(Two, record => Put(record, _stage, "order", "two"));

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        var all = string.Join('\n', first);
        Assert.All(["\"hint\":\"one\"", "\"shape\":\"two\"", "\"note\":\"one\"", "\"until\":\"two\"", "\"colour\":\"one\"", "\"order\":\"two\""], part => Assert.Contains(part, all, StringComparison.Ordinal));
    }

    /// <summary>A state this version doesn't know in one copy and a refusal in the other are two different things said, so agents ask and the unknown one isn't written back over it.</summary>
    [Fact]
    public void An_unknown_state_of_a_link_never_wins_over_what_the_other_copy_says()
    {
        File.Copy(One, Two);
        Later(One, _titles[0], entry => Set(entry, _linksKey, "\"member\"", "\"always\""));
        Later(Two, _titles[0], entry => Set(entry, _linksKey, "\"member\"", "\"left\""));

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        var links = first.Single(line => line.StartsWith($"{_titles[0]} {_linksKey}=", StringComparison.Ordinal));
        Assert.Contains("\"state\":\"ask\"", links, StringComparison.Ordinal);
        Assert.DoesNotContain("always", links, StringComparison.Ordinal);
    }

    /// <summary>Someone who can edit a copy can put any amount in it; a merge takes over only so much, leaves out only what doesn't fit, and says so.</summary>
    [Fact]
    public void A_merge_takes_over_what_fits_its_bound_and_names_the_item_that_had_more()
    {
        File.Copy(One, Two);
        Later(One, _titles[0], entry =>
        {
            entry.CustomData.Set("keypaste.heap-a", new string('x', 60_000));
            entry.CustomData.Set("keypaste.heap-b", new string('x', 10_000));
            entry.CustomData.Set("keypaste.heap-c", "small");
        });
        Later(Two, _titles[0], entry => entry.CustomData.Set(_keys[1], "later"));
        Later(One, _titles[1], entry => entry.CustomData.Set(_keys[1], "fits"));
        Later(Two, _titles[1], entry => entry.CustomData.Set(_keys[0], "fits"));

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Equal(["a", "c"], first.Where(line => line.StartsWith($"{_titles[0]} keypaste.heap-", StringComparison.Ordinal)).Select(line => line[$"{_titles[0]} keypaste.heap-".Length..][..1]));
        Assert.All(_reports, report => Assert.Equal([_titles[0]], report.Conflicts.Select(conflict => conflict.Item.Title)));
        Assert.All(_reports, report => Assert.Equal([_titles[1]], report.Combined.Select(item => item.Title)));
    }

    /// <summary>A part that alone is past the bound is left out as its record is read, and the merge says that too; the version that had it is in the history whole.</summary>
    [Fact]
    public void A_merge_names_an_item_whose_field_had_one_part_past_the_bound()
    {
        File.Copy(One, Two);
        Later(One, _titles[0], entry => Put(entry, _field, _parts[1], new string('x', 70_000)));
        Later(Two, _titles[0], entry => entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, "kim")));

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.Null(Held(_titles[0], _field, _parts[1]));
        Assert.All(_reports, report => Assert.Equal([_titles[0]], report.Conflicts.Select(conflict => conflict.Item.Title)));
        Assert.Contains(ForeignEdit.Read<IReadOnlyList<string?>>(Path.Combine(_directory, "one-way", "vault.kdbx"), _master, database => [.. ItemIn(database, _titles[0]).History.Select(version => version.CustomData.Get(_layoutKey))]), text => text?.Length > 70_000);
    }

    /// <summary>The bound is one for the whole item, wherever in it the parts are.</summary>
    [Fact]
    public void Parts_in_several_places_of_an_item_count_together()
    {
        File.Copy(One, Two);
        Later(One, _titles[0], entry =>
        {
            entry.CustomData.Set(_keys[1], new string('x', 25_000));
            Put(entry, _field, _parts[1], new string('x', 25_000));
            Put(entry, _link, _parts[1], new string('x', 25_000));
        });
        Later(Two, _titles[0], entry => entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, "kim")));

        var (first, second) = MergedBothWays();

        Assert.Equal(first, second);
        Assert.InRange(string.Concat(first).Count(character => character == 'x'), 50_000, 64 * 1024);
    }

    /// <summary>A folder keeps no history, so nothing tells a merge that it was made before: the bound counts what the folder holds already.</summary>
    [Fact]
    public void A_merge_repeated_with_a_copy_that_had_too_much_adds_nothing_more()
    {
        File.Copy(One, Two);
        InRoot(One, root => Enumerable.Range(0, 12).ToList().ForEach(at => root.CustomData.Set($"keypaste.heap-{at:D2}", new string('x', 10_000))));
        InRoot(Two, root => root.CustomData.Set("keypaste.root", "later"));
        var again = Path.Combine(_directory, "again.kdbx");
        File.Copy(One, again);

        var once = Merge(Two, One, "once");
        var twice = Merge(once, again, "twice", VaultMergeSaveOutcome.Updated);

        Assert.Equal(6, State(once).Count(line => line.StartsWith("root keypaste.heap-", StringComparison.Ordinal)));
        Assert.Equal(State(once), State(twice));
    }

    [Fact]
    public void A_merge_repeated_with_the_same_copies_adds_nothing_more()
    {
        File.Copy(One, Two);
        Later(One, _titles[0], entry => entry.CustomData.Set(_keys[0], "one"));
        Later(Two, _titles[0], entry => entry.CustomData.Set(_keys[1], "two"));
        var again = Path.Combine(_directory, "again.kdbx");
        File.Copy(Two, again);

        var once = Merge(One, Two, "once");
        var twice = Merge(once, again, "twice");

        Assert.Equal(State(once), State(twice));
    }

    private (IReadOnlyList<string> First, IReadOnlyList<string> Second) MergedBothWays()
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        return (State(Merge(One, Two, "one-way")), State(Merge(Two, One, "other-way")));
    }

    private string Merge(string vaultPath, string copyPath, string into, VaultMergeSaveOutcome? orElse = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_directory, into)).FullName;
        var vault = Path.Combine(folder, "vault.kdbx");
        var copy = Path.Combine(folder, "vault (conflicted copy 2026-11-09 120000).kdbx");
        File.Copy(vaultPath, vault);
        File.Copy(copyPath, copy);

        using var open = ClaimedVault.Open(vault, _master, _clock);
        var merged = open.MergeConflictedCopy(copy, save: true);
        merged.Copy?.Dispose();
        Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved || merged.Outcome == orElse, $"{merged.Outcome} {merged.Reason}");
        _reports.Add(merged.Report!);
        return vault;
    }

    /// <summary>Everything of the items, the projects' records and the root group that a merge decides, in one order.</summary>
    private static IReadOnlyList<string> State(string path) => ForeignEdit.Read<IReadOnlyList<string>>(path, _master, database =>
    [
        .. database.RootGroup.GetEntries(true)
            .SelectMany(entry => entry.Strings.Select(field => $"{field.Key}={field.Value.ReadString()}")
                .Concat(entry.CustomData.Where(item => item.Key.StartsWith("keypaste.", StringComparison.Ordinal)).Select(item => $"{item.Key}={item.Value}"))
                .Append($"modified={entry.LastModificationTime:O}")
                .Select(line => $"{entry.Strings.ReadSafe(PwDefs.TitleField)} {line}"))
            .Concat(database.RootGroup.CustomData.Where(item => item.Key != "keypaste.save-count").Select(item => $"root {item.Key}={item.Value}"))
            .Order(StringComparer.Ordinal),
    ]);

    private static EntryName Item(string title) => new(string.Empty, title);

    private static PwEntry ItemIn(PwDatabase database, string title) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == title);

    private static void Set(PwEntry entry, string key, string from, string to)
    {
        var held = entry.CustomData.Get(key);
        Assert.Contains(from, held, StringComparison.Ordinal);
        entry.CustomData.Set(key, held.Replace(from, to, StringComparison.Ordinal));
    }

    /// <summary>An edit as a later keypaste makes it: a version kept and a new date.</summary>
    private void Later(string path, string title, Action<PwEntry> edit)
    {
        _clock.Advance(TimeSpan.FromSeconds(10));
        ForeignEdit.Apply(path, _master, title, Now, edit);
    }

    /// <summary>An edit as KeePassXC makes it: the version it keeps holds no custom data, and the item's own stays.</summary>
    private void InKeePassXc(string path, string title, Action<PwEntry> edit)
    {
        Later(path, title, entry =>
        {
            var kept = entry.History.GetAt(entry.History.UCount - 1).CustomData;
            kept.Select(item => item.Key).ToList().ForEach(key => kept.Remove(key));
            edit(entry);
        });
    }

    private void InRecord(string path, Action<PwEntry> edit)
    {
        _clock.Advance(TimeSpan.FromSeconds(10));
        ForeignEdit.InFile(path, _master, database =>
        {
            var record = RecordIn(database);
            record.CreateBackup(database);
            edit(record);
            record.LastModificationTime = Now;
        });
    }

    private void InRoot(string path, Action<PwGroup> edit)
    {
        _clock.Advance(TimeSpan.FromSeconds(10));
        ForeignEdit.InFile(path, _master, database =>
        {
            edit(database.RootGroup);
            database.RootGroup.LastModificationTime = Now;
        });
    }

    private void InPlace(string path, string place, Action<PwEntry> edit)
    {
        if (place == _stage)
        {
            InRecord(path, edit);
        }
        else
        {
            Later(path, _titles[0], edit);
        }
    }

    private static PwEntry RecordIn(PwDatabase database) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.ParentGroup.Name == "projects" && entry.Strings.Exists("keypaste.project"));

    /// <summary>What the first merge of <see cref="MergedBothWays"/> left in one place, or null.</summary>
    private string? Held(string title, string place, string name) =>
        Cells(Path.Combine(_directory, "one-way", "vault.kdbx")).GetValueOrDefault((title, place, name));

    /// <summary>Every part the model knows of, in each item and the project's record.</summary>
    private static Dictionary<(string Title, string Place, string Name), string> Cells(string path) => ForeignEdit.Read(path, _master, database =>
        _titles.Select(title => (Title: title, Entry: ItemIn(database, title)))
            .SelectMany(each => new[] { (_data, _keys[0]), (_data, _keys[1]), (_field, _parts[0]), (_field, _parts[1]), (_link, _parts[0]), (_link, _parts[1]), (_type, string.Empty) }
                .Select(cell => (each.Title, Place: cell.Item1, Name: cell.Item2, Value: Get(each.Entry, cell.Item1, cell.Item2))))
            .Concat(_parts.Select(part => (Title: _record, Place: _stage, Name: part, Value: Get(RecordIn(database), _stage, part))))
            .Where(cell => cell.Value is not null)
            .ToDictionary(cell => (cell.Title, cell.Place, cell.Name), cell => cell.Value!));

    private static string? Get(PwEntry entry, string place, string name) =>
        place == _data ? entry.CustomData.Get(name) : Read(entry, place).Object[place == _type ? "type" : name]?.GetValue<string>();

    /// <summary>Sets one part, or takes it away for null.</summary>
    private static void Put(PwEntry entry, string place, string name, string? value)
    {
        if (place == _data)
        {
            entry.CustomData.Remove(name);

            if (value is not null)
            {
                entry.CustomData.Set(name, value);
            }

            return;
        }

        var (root, held) = Read(entry, place);
        held.Remove(place == _type ? "type" : name);

        if (value is not null)
        {
            held[place == _type ? "type" : name] = value;
        }

        if (place == _stage)
        {
            entry.Strings.Set("keypaste.stages", new ProtectedString(false, root.ToJsonString()));
        }
        else
        {
            entry.CustomData.Set(place == _link ? _linksKey : _layoutKey, root.ToJsonString());
        }
    }

    private static (JsonNode Root, JsonObject Object) Read(PwEntry entry, string place)
    {
        var root = JsonNode.Parse(place == _stage ? entry.Strings.ReadSafe("keypaste.stages") : entry.CustomData.Get(place == _link ? _linksKey : _layoutKey))!;
        return (root, place switch
        {
            _stage => root[0]!.AsObject(),
            _link => root["in"]![0]!.AsObject(),
            _ => root.AsArray().Single(field => field!["name"]!.GetValue<string>() == "Phrase")!.AsObject(),
        });
    }

    private void Delete(string path, string title)
    {
        _clock.Advance(TimeSpan.FromSeconds(10));
        ForeignEdit.InFile(path, _master, database =>
        {
            var entry = ItemIn(database, title);
            entry.ParentGroup.Entries.Remove(entry);
            database.DeletedObjects.Add(new PwDeletedObject(entry.Uuid, Now));
        });
    }

    private void InKeypaste(string path, Action<Vault> change)
    {
        using var vault = ClaimedVault.Open(path, _master, _clock);
        change(vault);
        vault.Save();
    }
}
