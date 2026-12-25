using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

// Each merged vault is handed back in a pair, which the test disposes.
#pragma warning disable CA2000

/// <summary>What two copies of one item or folder each changed, merged as another program's save and as a conflicted copy, each way round.</summary>
[Trait("Level", "Integration")]
public sealed class MergeCombinationTests : IDisposable
{
    private const string _password = "correct horse battery staple";
    private const string _work = "work";

    private static readonly EntryName _item = new(_work, "stripe");
    private static readonly DateTimeOffset _start = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-combination-").FullName;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string CopyPath => Path.Combine(_directory, "vault (conflicted copy 2026-11-09 120000).kdbx");

    public MergeCombinationTests()
    {
        using var vault = ClaimedVault.Create(VaultPath, _password, new ManualClock(_start));
        vault.AddEntry(new VaultEntry { Title = "stripe", GroupPath = _work, Username = "user", Password = "stripe-0" });
        vault.AddEntry(new VaultEntry { Title = "github", GroupPath = "other", Username = "user", Password = "github-0" });
        vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit(null, "Region", "eu-west", Protect: false, Type: FieldType.Text)] });
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    public static TheoryData<bool, bool> Ways => new()
    {
        { false, false },
        { false, true },
        { true, false },
        { true, true },
    };

    [Theory]
    [MemberData(nameof(Ways))]
    public void A_new_note_joins_with_its_type(bool forked, bool swapped) => Joins(forked, swapped, FieldType.Note, "call back on Monday", hide: false);

    [Theory]
    [MemberData(nameof(Ways))]
    public void A_new_hidden_note_joins_with_its_type_and_mark(bool forked, bool swapped) => Joins(forked, swapped, FieldType.Note, "call back on Monday", hide: true);

    [Theory]
    [MemberData(nameof(Ways))]
    public void A_new_private_key_joins_with_its_type(bool forked, bool swapped) => Joins(forked, swapped, FieldType.PrivateKey, "made-up-key", hide: false);

    [Theory]
    [MemberData(nameof(Ways))]
    public void A_new_plain_field_joins_with_its_type(bool forked, bool swapped) => Joins(forked, swapped, FieldType.Text, "blue-green", hide: false);

    /// <summary>What one copy changes besides the fields whose type and hiding the other copy chose.</summary>
    private static readonly Dictionary<string, Action<Vault>> _otherChanges = new()
    {
        ["password"] = NewPassword,
        ["username"] = vault => Edit(vault, new ItemEdit { Username = "kim" }),
        ["website"] = vault => Edit(vault, new ItemEdit { Url = "https://two.test" }),
        ["notes"] = vault => Edit(vault, new ItemEdit { Notes = "other notes" }),
        ["another field"] = vault => Edit(vault, new ItemEdit { Fields = [new FieldEdit("Region", "Region", "us-east")] }),
        ["a new field"] = vault => Edit(vault, new ItemEdit { Fields = [new FieldEdit(null, "Zone", "z1", Protect: false, Type: FieldType.Text)] }),
    };

    public static TheoryData<string, bool, bool, bool> ChosenAndChanged()
    {
        TheoryData<string, bool, bool, bool> cases = [];

        foreach (var change in _otherChanges.Keys)
        {
            foreach (var chosenFirst in new[] { true, false })
            {
                cases.Add(change, chosenFirst, false, false);
                cases.Add(change, chosenFirst, false, true);
                cases.Add(change, chosenFirst, true, false);
                cases.Add(change, chosenFirst, true, true);
            }
        }

        return cases;
    }

    /// <summary>What one copy hid stays hidden with the type chosen for it, and no agent gets it unasked, whatever the other copy changed, before or after.</summary>
    [Theory]
    [MemberData(nameof(ChosenAndChanged))]
    public async Task Types_and_hiding_chosen_on_one_copy_stay_beside_the_others_change(string change, bool chosenFirst, bool forked, bool swapped)
    {
        using (var vault = Open(VaultPath, 0))
        {
            Edit(vault, new ItemEdit
            {
                Notes = "own notes",
                Fields =
                [
                    new FieldEdit(null, "Site", "https://hooks.test/abc", Protect: false, Type: FieldType.Url, TypeGuessed: true),
                    new FieldEdit(null, "Signer", "made-up-key", Protect: false, Type: FieldType.Text, TypeGuessed: true),
                    new FieldEdit(null, "Lines", "one\ntwo", Protect: false, Type: FieldType.Text, TypeGuessed: true),
                ],
            });
            vault.Save();
        }

        var other = _otherChanges[change];
        var (merged, report) = Merge(forked, swapped, 1, chosenFirst ? Choose : other, 2, chosenFirst ? other : Choose);
        using var held = merged;

        Assert.Equal(
            "Site Secret protected, Signer PrivateKey protected, Lines Note protected hidden, notes hidden " + Told(report),
            $"{StateOf(merged, "Site")}, {StateOf(merged, "Signer")}, {StateOf(merged, "Lines")}, notes{(merged.NotesField(_item)!.IsMarkedHidden ? " hidden" : string.Empty)} {Told(report)}");
        Assert.True(Holds(merged, change), $"the change of {change} is gone, {Told(report)}");

        foreach (var field in new[] { "Site", "Signer", "Lines", "notes" })
        {
            Assert.False(await GetsUnaskedAsync(merged, field), $"an agent gets {field} unasked");
        }

        static void Choose(Vault vault)
        {
            Edit(vault, new ItemEdit
            {
                Fields =
                [
                    new FieldEdit("Site", "Site", Protect: true, Type: FieldType.Secret),
                    new FieldEdit("Signer", "Signer", Protect: true, Type: FieldType.PrivateKey),
                    new FieldEdit("Lines", "Lines", Protect: true, Type: FieldType.Note),
                ],
            });
            Assert.True(vault.SetNoteHidden(_item, "Lines", hidden: true));
            Assert.True(vault.SetNoteHidden(_item, PwDefs.NotesField, hidden: true));
        }
    }

    private static string StateOf(Vault vault, string name)
    {
        var field = vault.Fields(_item)!.Single(each => each.Name == name);
        return $"{name} {field.Type}{(field.IsTypeGuessed ? " guessed" : string.Empty)}{(field.IsProtected ? " protected" : string.Empty)}{(field.IsMarkedHidden ? " hidden" : string.Empty)}";
    }

    private static bool Holds(Vault vault, string change) => change switch
    {
        "password" => vault.Find(_item)!.Password == "newer",
        "username" => vault.Find(_item)!.Username == "kim",
        "website" => vault.Find(_item)!.Url == "https://two.test",
        "notes" => vault.Find(_item)!.Notes == "other notes",
        "another field" => vault.ReadField(_item, "Region") == "us-east",
        _ => vault.ReadField(_item, "Zone") == "z1",
    };

    private static async Task<bool> GetsUnaskedAsync(Vault vault, string field)
    {
        FakeChannel channel = new() { Answer = ApprovalAnswer.Denied };
        using ApprovalGate gate = new(channel, new ManualClock(), ApprovalLimits.Default);
        ApproverHandler handler = new(new VaultCredentialSource(() => vault), new VaultEntryNameLister(() => vault), gate, new FakeAgentRules { Rules = AgentRules.Defaults });
        var reply = await handler.RequestAsync(
            new CredentialRequest
            {
                Entry = $"{_item.GroupPath}/{_item.Title}",
                Field = field,
                Reason = "read it",
                Exposure = ["**"],
                ClientName = "claude-code",
                ClientLabel = "claude-code",
            },
            "conn-1",
            TestContext.Current.CancellationToken);
        return reply.Value is not null;
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void A_new_value_of_a_plain_field_joins_with_its_type(bool forked, bool swapped)
    {
        var (merged, _) = Merge(forked, swapped, 1, vault => Edit(vault, new ItemEdit { Fields = [new FieldEdit("Region", "Region", "us-east")] }), 2, NewPassword);
        using var held = merged;

        Assert.Equal(("us-east", "FieldType Text, guessed False"), (merged.ReadField(_item, "Region"), TypeOf(merged, "Region")));
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void A_type_and_a_name_changed_together_both_join(bool forked, bool swapped)
    {
        var (merged, report) = Merge(
            forked,
            swapped,
            1,
            vault => Edit(vault, new ItemEdit { Username = "kim", Fields = [new FieldEdit("Region", "Region", Protect: true, Type: FieldType.Secret)] }),
            2,
            NewPassword);
        using var held = merged;

        Assert.Equal("kim", merged.Find(_item)!.Username);
        Assert.Equal("FieldType Secret, guessed False " + Told(report), TypeOf(merged, "Region") + " " + Told(report));
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void A_type_changed_alone_joins_or_is_a_conflict(bool forked, bool swapped)
    {
        var (merged, report) = Merge(forked, swapped, 1, vault => Edit(vault, new ItemEdit { Fields = [new FieldEdit("Region", "Region", Protect: true, Type: FieldType.Secret)] }), 2, NewPassword);
        using var held = merged;

        Assert.True(TypeOf(merged, "Region") == "FieldType Secret, guessed False" || report.Conflicts.Count == 1, TypeOf(merged, "Region") + " " + Told(report));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Types_stay_when_an_earlier_release_edits_the_item(bool forked, bool swapped)
    {
        using (var vault = Open(VaultPath, 1))
        {
            Edit(vault, new ItemEdit { Fields = [new FieldEdit(null, "Memo", "call back on Monday", Protect: true, Type: FieldType.Note), new FieldEdit(null, "Signing", "made-up-key", Protect: true, Type: FieldType.PrivateKey)] });
            Assert.True(vault.SetNoteHidden(_item, "Memo", hidden: true));
            vault.Save();
        }

        File.Copy(VaultPath, CopyPath);
        var earlier = swapped ? VaultPath : CopyPath;
        var ours = swapped ? CopyPath : VaultPath;
        Vault merged;
        VaultMergeReport report;

        if (forked)
        {
            EarlierReleaseEdits(earlier, _start.AddDays(3));
            using (var vault = Open(ours, 2))
            {
                vault.UpdateEntry(new VaultEntry { Title = "github", GroupPath = "other", Username = "user", Password = "github-1" });
                vault.Save();
            }

            (merged, report) = MergeCopy();
        }
        else
        {
            using var open = Open(VaultPath, 2);
            EarlierReleaseEdits(CopyPath, _start.AddDays(3));
            (merged, report) = MergeInto(open);
        }

        using var held = merged;
        Assert.Equal("kim", merged.Find(_item)!.Username);
        Assert.Equal(
            "Memo FieldType Note, guessed False hidden True; Signing FieldType PrivateKey, guessed False",
            $"Memo {TypeOf(merged, "Memo")} hidden {merged.Fields(_item)!.Single(field => field.Name == "Memo").IsMarkedHidden}; Signing {TypeOf(merged, "Signing")}");
        Assert.NotNull(report);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_item_recycled_after_an_edit_it_did_not_see_in_a_conflicted_copy_is_live_or_named(bool swapped) =>
        LiveOrNamed(Merge(forked: true, swapped, 1, NewPassword, 2, Recycle));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_item_edited_after_it_was_recycled_in_a_conflicted_copy_is_live_or_named(bool swapped) =>
        LiveOrNamed(Merge(forked: true, swapped, 1, Recycle, 2, NewPassword));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_item_moved_and_then_recycled_elsewhere_in_a_conflicted_copy_is_live_or_named(bool swapped) =>
        LiveOrNamed(Merge(forked: true, swapped, 1, vault => Assert.Equal(OrganizeOutcome.Moved, vault.MoveEntry(_item, "other", out _)), 2, Recycle));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_item_moved_to_two_folders_by_a_conflicted_copy_is_named(bool swapped)
    {
        var (merged, report) = Merge(
            forked: true,
            swapped,
            1,
            vault =>
            {
                Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "third", out _));
                Assert.Equal(OrganizeOutcome.Moved, vault.MoveEntry(_item, "third", out _));
            },
            2,
            vault => Assert.Equal(OrganizeOutcome.Moved, vault.MoveEntry(_item, "other", out _)));
        using var held = merged;

        Assert.Equal("other", merged.ReadEntries().Single(entry => entry.Title == "stripe").GroupPath);
        Assert.True(report.Places.Count > 0, Told(report));
    }

    /// <summary>Both changed one value in one second: the same one is current whichever way they merge, the other is in history, and the item is named.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_values_of_one_second_end_the_same_each_way(bool forked)
    {
        List<string> ends = [];

        foreach (var swapped in new[] { false, true })
        {
            var (merged, report) = Merge(
                forked,
                swapped,
                1,
                vault => Edit(vault, new ItemEdit { Password = "first" }),
                1,
                vault => Edit(vault, new ItemEdit { Password = "second" }));
            using var held = merged;
            var current = merged.Find(_item)!.Password;
            ends.Add(current);
            Assert.Contains(merged.ReadHistory(_item)!, revision => revision.Fields.Password == (current == "first" ? "second" : "first"));
            Assert.Single(report.Conflicts);
        }

        Assert.Equal(ends[0], ends[1]);
    }

    [Fact]
    public void The_same_copy_merged_twice_changes_nothing_more()
    {
        var (merged, _) = Merge(true, false, 1, vault => Edit(vault, new ItemEdit { Username = "kim", Url = "https://one.test" }), 2, NewPassword);
        var before = (merged.Find(_item)!.Username, merged.Find(_item)!.Password, merged.ReadHistory(_item)!.Count);
        merged.Dispose();
        var archived = Directory.EnumerateFiles(VaultBackups.DirectoryFor(VaultPath), "*conflicted*").Single();
        File.Copy(archived, CopyPath);

        var (again, _) = MergeCopy();
        using var held = again;

        Assert.Equal(before, (again.Find(_item)!.Username, again.Find(_item)!.Password, again.ReadHistory(_item)!.Count));
    }

    /// <summary>1.0.0 named a project's items by another kind, which a copy it wrote last still holds.</summary>
    [Theory]
    [MemberData(nameof(Ways))]
    public void A_saved_search_of_a_kinds_former_name_stays(bool forked, bool swapped)
    {
        const string former = """{"version":1,"groups":[{"id":"one","name":"one","conditions":[{"rule":"kind-is","value":"Environment"}]}]}""";
        ForeignEdit.InFile(VaultPath, _password, database => database.RootGroup.CustomData.Set(SmartGroups.CustomDataKey, former));
        File.Copy(VaultPath, CopyPath);
        ForeignEdit.Apply(swapped && forked ? VaultPath : CopyPath, _password, "stripe", _start.AddDays(1).UtcDateTime, entry => entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, "kim")));
        using var open = forked ? null : Open(VaultPath, 2);

        if (forked)
        {
            using var other = Open(swapped ? CopyPath : VaultPath, 2);
            Upgrades.VaultUpgrade.Run(other);
            other.Save();
        }
        else
        {
            Upgrades.VaultUpgrade.Run(open!);
            NewPassword(open!);
        }

        var (merged, report) = forked ? MergeCopy() : MergeInto(open!);
        using var held = merged;
        Upgrades.VaultUpgrade.Run(merged);
        Assert.True(merged.ReadSmartGroups().Count == 1, Told(report));
    }

    /// <summary>One note hidden on each copy, neither in what the other changed.</summary>
    [Theory]
    [MemberData(nameof(Ways))]
    public void Two_notes_hidden_apart_both_stay_hidden(bool forked, bool swapped)
    {
        using (var vault = Open(VaultPath, 0))
        {
            Edit(vault, new ItemEdit { Notes = "made-up notes", Fields = [new FieldEdit(null, "Memo", "call back on Monday", Protect: true, Type: FieldType.Note)] });
            vault.Save();
        }

        var (merged, report) = Merge(
            forked,
            swapped,
            1,
            vault => Assert.True(vault.SetNoteHidden(_item, "Memo", hidden: true)),
            2,
            vault => Assert.True(vault.SetNoteHidden(_item, PwDefs.NotesField, hidden: true)));
        merged.Dispose();

        var marks = ForeignEdit.Read(VaultPath, _password, database => Entry(database).CustomData.Get("keypaste.hidden-notes"));
        Assert.Equal("""["Memo","Notes"] """ + Told(report), marks + " " + Told(report));
    }

    /// <summary>The names a field had stay with it where one copy renamed it and the other changed another field.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_field_renamed_apart_keeps_the_names_it_had(bool forked, bool swapped)
    {
        using (var vault = Open(VaultPath, 0))
        {
            Edit(vault, new ItemEdit { Fields = [new FieldEdit(null, "Memo", "one"), new FieldEdit(null, "Zone", "eu")] });
            vault.Save();
        }

        var (merged, _) = Merge(
            forked,
            swapped,
            1,
            vault => Edit(vault, new ItemEdit { Fields = [new FieldEdit("Memo", "Remark")] }),
            2,
            vault => Edit(vault, new ItemEdit { Fields = [new FieldEdit("Zone", "Zone", "us")] }));
        merged.Dispose();

        var (kept, isHeld) = ForeignEdit.Read(VaultPath, _password, database => (Entry(database).CustomData.Get("keypaste.former-names"), Entry(database).Strings.Exists("Remark")));
        Assert.Equal((true, """{"Remark":["Memo"]}"""), (isHeld, kept));
    }

    /// <summary>Where the copy without a rename wins whole, the field has its old name again and the new one among the names it had.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_field_whose_rename_lost_keeps_the_name_it_was_given(bool forked, bool swapped)
    {
        using (var vault = Open(VaultPath, 0))
        {
            Edit(vault, new ItemEdit { Fields = [new FieldEdit(null, "Memo", "one")] });
            vault.Save();
        }

        ForeignEdit.InFile(VaultPath, _password, database => database.HistoryMaxItems = 0);
        var (merged, _) = Merge(forked, swapped, 1, vault => Edit(vault, new ItemEdit { Fields = [new FieldEdit("Memo", "Remark")] }), 2, NewPassword);
        merged.Dispose();

        var (kept, isOld) = ForeignEdit.Read(VaultPath, _password, database => (Entry(database).CustomData.Get("keypaste.former-names"), Entry(database).Strings.Exists("Memo")));
        Assert.Equal((true, """{"Memo":["Remark"]}"""), (isOld, kept));
    }

    /// <summary>With no history, or one an edit after another filled, each copy's change of its own field is current or its item is named.</summary>
    [Theory]
    [InlineData(false, false, 0, 1)]
    [InlineData(false, true, 0, 1)]
    [InlineData(true, false, 0, 1)]
    [InlineData(true, true, 0, 1)]
    [InlineData(false, false, 3, 6)]
    [InlineData(false, true, 3, 6)]
    [InlineData(true, false, 3, 6)]
    [InlineData(true, true, 3, 6)]
    public void Two_fields_changed_apart_join_or_are_named_with_a_short_history(bool forked, bool swapped, int limit, int edits)
    {
        ForeignEdit.InFile(VaultPath, _password, database => database.HistoryMaxItems = limit);
        var (merged, report) = Merge(
            forked,
            swapped,
            1,
            vault => Edit(vault, new ItemEdit { Username = "kim" }),
            2,
            vault =>
            {
                for (var edit = 1; edit <= edits; edit++)
                {
                    Edit(vault, new ItemEdit { Password = edit == edits ? "newer" : $"made-up-{edit}" });
                }
            });
        using var held = merged;

        Assert.Equal("newer", merged.Find(_item)!.Password);
        Assert.True(merged.Find(_item)!.Username == "kim" || (report.Conflicts.Count == 1 && merged.ReadHistory(_item)!.Any(revision => revision.Fields.Username == "kim")), Told(report));
    }

    private void Joins(bool forked, bool swapped, FieldType type, string value, bool hide)
    {
        var (merged, _) = Merge(
            forked,
            swapped,
            1,
            vault =>
            {
                Edit(vault, new ItemEdit { Fields = [new FieldEdit(null, "Memo", value, Protect: type != FieldType.Text, Type: type)] });

                if (hide)
                {
                    Assert.True(vault.SetNoteHidden(_item, "Memo", hidden: true));
                }
            },
            2,
            NewPassword);
        using var held = merged;

        Assert.Equal(("newer", value), (merged.Find(_item)!.Password, merged.ReadField(_item, "Memo")));
        Assert.Equal(
            $"FieldType {type}, guessed False hidden {hide}",
            $"{TypeOf(merged, "Memo")} hidden {merged.Fields(_item)!.Single(field => field.Name == "Memo").IsMarkedHidden}");
    }

    private static void LiveOrNamed((Vault Merged, VaultMergeReport Report) result)
    {
        using var merged = result.Merged;
        var live = merged.ReadEntries().Any(entry => entry.Title == "stripe");
        Assert.True(live || result.Report.Kept.Count + result.Report.Places.Count + result.Report.Removed.Count > 0, Told(result.Report));
    }

    private static void Edit(Vault vault, ItemEdit edit) => Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, edit).Outcome);

    private static void NewPassword(Vault vault) => Edit(vault, new ItemEdit { Password = "newer" });

    private static void Recycle(Vault vault) => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_item));

    private static string TypeOf(Vault vault, string field) =>
        vault.Fields(_item)!.Single(each => each.Name == field) is var found ? $"FieldType {found.Type}, guessed {found.IsTypeGuessed}" : string.Empty;

    private static string Told(VaultMergeReport report) =>
        $"[conflicts {report.Conflicts.Count}, combined {report.Combined.Count}, kept {report.Kept.Count}, renamed {string.Join(',', report.RenamedGroups.Select(group => group.LostName))}, "
        + $"places {string.Join(',', report.Places.Select(place => place.Outcome))}, removed {report.Removed.Count}, taken {report.Taken.Count}]";

    private static PwEntry Entry(PwDatabase database) => database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "stripe");

    private static void EarlierReleaseEdits(string path, DateTimeOffset at) => ForeignEdit.Apply(path, _password, "stripe", at.UtcDateTime, entry =>
    {
        entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, "kim"));
        entry.CustomData.Set("keypaste.fields", """[{"name":"Region"},{"name":"Memo"},{"name":"Signing"}]""");
    });

    private static string Fresh(string path)
    {
        File.Delete(path);
        return path;
    }

    private static Vault Open(string path, int day) => ClaimedVault.Open(path, _password, new ManualClock(_start.AddDays(day)));

    /// <summary>Both copies start as one file; the first change is the merging copy's, or the file's when swapped.</summary>
    private (Vault Merged, VaultMergeReport Report) Merge(bool forked, bool swapped, int firstDay, Action<Vault> first, int secondDay, Action<Vault> second)
    {
        var start = Path.Combine(_directory, "start.kdbx");

        if (!File.Exists(start))
        {
            File.Copy(VaultPath, start);
        }

        File.Copy(start, Fresh(VaultPath));
        File.Copy(start, Fresh(CopyPath));
        var (mineDay, mine, theirDay, theirs) = swapped ? (secondDay, second, firstDay, first) : (firstDay, first, secondDay, second);

        if (forked)
        {
            Save(CopyPath, mineDay, mine);
            Save(VaultPath, theirDay, theirs);
            return MergeCopy();
        }

        using var open = Open(VaultPath, mineDay);
        mine(open);
        Save(CopyPath, theirDay, theirs);
        return MergeInto(open);
    }

    private static void Save(string path, int day, Action<Vault> change)
    {
        using var vault = Open(path, day);
        change(vault);
        vault.Save();
    }

    private (Vault Merged, VaultMergeReport Report) MergeCopy()
    {
        using var open = Open(VaultPath, 5);
        var result = open.MergeConflictedCopy(CopyPath, save: true);
        Assert.True(result.Outcome == VaultMergeSaveOutcome.Saved, result.Reason);
        return (Open(VaultPath, 6), result.Report!);
    }

    /// <summary>Puts the other copy's save in the vault's place, as another program or a sync tool does, and merges it as the app does.</summary>
    private (Vault Merged, VaultMergeReport Report) MergeInto(Vault open)
    {
        File.Copy(CopyPath, VaultPath, overwrite: true);
        var result = open.MergeAnotherSave();
        Assert.True(result.Copy is not null, result.Reason);
        result.Copy.Save();
        return (result.Copy, result.Report!);
    }
}
