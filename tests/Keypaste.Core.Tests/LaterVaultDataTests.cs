using System.Reflection;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Approval;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Parts a later keypaste could add to a vault of this format stay in the file through this version's own saves and merges.</summary>
[Trait("Level", "Integration")]
public sealed class LaterVaultDataTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _layoutKey = "keypaste.fields";
    private const string _linksKey = "keypaste.identity";
    private const string _key = "-----BEGIN PRIVATE KEY-----\nTUFERSBVUA==\n-----END PRIVATE KEY-----\n";

    private static readonly EntryName _item = new("work", "stripe");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-later-data-").FullName;
    private readonly ManualClock _clock = new();

    public LaterVaultDataTests()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master, _clock);
        vault.CreateGroup(string.Empty, _item.GroupPath, out _);
        vault.CreateEntry(
            new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Username = "sam" },
            [
                new FieldWrite("Phrase", "made up words", Type: FieldType.Secret),
                new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text),
            ],
            []);
        Assert.True(vault.AddTag(_item, "env:shop"));
        vault.Save();
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string CopyPath => Path.Combine(_directory, "vault (conflicted copy 2026-11-09 120000).kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void An_unknown_field_type_reads_as_a_guessed_secret()
    {
        LaterType();
        using var vault = Open();
        var field = vault.Fields(_item)!.Single(each => each.Name == "Phrase");
        Assert.Equal((FieldType.Secret, true), (field.Type, field.IsTypeGuessed));
    }

    [Fact]
    public void An_unknown_field_type_stays_when_the_vault_is_opened_and_saved()
    {
        LaterType();
        Change(VaultPath, vault => vault.AddEntry(new VaultEntry { Title = "another" }));
        Assert.Contains("\"seed-phrase\"", Data(_layoutKey), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_field_type_stays_when_another_app_adds_a_field_beside_it()
    {
        LaterType();
        InItem(entry => entry.Strings.Set("Added", new ProtectedString(false, "elsewhere")));
        Change(VaultPath, _ => { });
        Assert.Contains("\"seed-phrase\"", Data(_layoutKey), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Username")]
    [InlineData("Region")]
    [InlineData("Added")]
    public void An_unknown_field_type_stays_when_something_else_of_the_item_is_edited(string what)
    {
        LaterType();
        Change(VaultPath, vault => vault.EditItem(_item, Edit(what)));
        Assert.Contains("\"seed-phrase\"", Data(_layoutKey), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_part_of_a_fields_record_stays_when_another_field_is_edited()
    {
        Set(_layoutKey, "\"name\":\"Phrase\"", "\"name\":\"Phrase\",\"later\":\"kept\"");
        Change(VaultPath, vault => vault.EditItem(_item, Edit("Region")));
        Assert.Contains("\"later\":\"kept\"", Data(_layoutKey), StringComparison.Ordinal);
    }

    /// <summary>A type stays through a new name and a new value, and still shows to nobody.</summary>
    [Fact]
    public void An_unknown_field_type_stays_when_its_field_is_renamed_or_given_another_value()
    {
        LaterType();
        Change(VaultPath, vault => vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("Phrase", "Words", "other words")] }));
        Assert.Contains("{\"name\":\"Words\",\"type\":\"seed-phrase\"", Data(_layoutKey), StringComparison.Ordinal);

        using var vault = Open();
        var field = vault.Fields(_item)!.Single(each => each.Name == "Words");
        Assert.Equal((FieldType.Secret, true, true), (field.Type, field.IsTypeGuessed, field.IsProtected));
    }

    [Fact]
    public void A_picked_type_takes_the_place_of_an_unknown_one_and_of_its_unknown_parts()
    {
        Set(_layoutKey, "\"name\":\"Phrase\",\"type\":\"secret\"", "\"name\":\"Phrase\",\"later\":\"kept\",\"type\":\"seed-phrase\"");
        Change(VaultPath, vault => vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("Phrase", "Phrase", Type: FieldType.Secret)] }));
        Assert.Contains("{\"name\":\"Phrase\",\"type\":\"secret\"}", Data(_layoutKey), StringComparison.Ordinal);
    }

    /// <summary>A new field takes nothing over from one of its name that went in the same edit.</summary>
    [Fact]
    public void A_new_field_under_the_name_of_one_removed_starts_without_its_unknown_parts()
    {
        LaterType();
        Change(VaultPath, vault => vault.EditItem(_item, new ItemEdit
        {
            Fields = [new FieldEdit("Phrase", null), new FieldEdit(null, "Phrase", "new", Protect: false, Type: FieldType.Text)],
        }));
        Assert.DoesNotContain("seed-phrase", Data(_layoutKey), StringComparison.Ordinal);
    }

    /// <summary>A value given out less than a Secret is typed as what it is, whatever the unknown type was.</summary>
    [Fact]
    public void A_private_key_put_in_a_field_of_an_unknown_type_is_one()
    {
        LaterType();
        const string key = "-----BEGIN PRIVATE KEY-----\nTUFERSBVUA==\n-----END PRIVATE KEY-----\n";
        Change(VaultPath, vault => vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("Phrase", "Phrase", key)] }));
        using var vault = Open();
        Assert.Equal(FieldType.PrivateKey, vault.Fields(_item)!.Single(each => each.Name == "Phrase").Type);
    }

    /// <summary>A type written as anything but a text is no missing one, which would be guessed and might show.</summary>
    [Fact]
    public void A_type_that_is_no_text_counts_as_an_unknown_one_and_stays()
    {
        Set(_layoutKey, "\"name\":\"Region\",\"type\":\"text\"", "\"name\":\"Region\",\"type\":{\"of\":\"list\"}");
        Change(VaultPath, vault => vault.EditItem(_item, Edit("Username")));
        Assert.Contains("\"type\":{\"of\":\"list\"}", Data(_layoutKey), StringComparison.Ordinal);
        using var vault = Open();
        Assert.Equal((FieldType.Secret, true), vault.Fields(_item)!.Where(each => each.Name == "Region").Select(each => (each.Type!.Value, each.IsTypeGuessed)).Single());
    }

    [Fact]
    public void Of_more_unknown_parts_than_the_bound_only_one_that_does_not_fit_is_left_out()
    {
        Set(_layoutKey, "\"name\":\"Phrase\"", $"\"name\":\"Phrase\",\"first\":\"kept\",\"later\":\"{new string('x', 100_000)}\",\"small\":\"kept\"");
        Change(VaultPath, vault => vault.EditItem(_item, Edit("Region")));
        Assert.InRange(Data(_layoutKey).Length, 1, 1_000);
        Assert.Contains("\"first\":\"kept\",\"small\":\"kept\"", Data(_layoutKey), StringComparison.Ordinal);
    }

    /// <summary>However a value is written, a private key put where the type is unknown is one, which no rule for secrets gives out.</summary>
    [Theory]
    [InlineData("the project's table", false)]
    [InlineData("the project's table", true)]
    [InlineData("the item's page", false)]
    [InlineData("the field alone", false)]
    [InlineData("a project's import", false)]
    public void A_private_key_written_over_an_unknown_type_is_one_on_every_path(string how, bool isMarked)
    {
        const string key = "-----BEGIN PRIVATE KEY-----\nTUFERSBVUA==\n-----END PRIVATE KEY-----\n";
        Change(VaultPath, vault =>
        {
            ProjectTableEdit.Apply(vault, "shop", [new ProjectTableChange(ProjectTableChangeKind.SetValue, "SIGNING", "dev", "made-up")]);

            if (isMarked)
            {
                ProjectTableEdit.Apply(vault, "shop", [new ProjectTableChange(ProjectTableChangeKind.MarkNotSecret, "SIGNING")]);
            }
        });
        ForeignEdit.InFile(VaultPath, _master, database =>
        {
            var own = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe("Title") == "SIGNING");
            own.CustomData.Set(_layoutKey, """[{"name":"SIGNING","type":"seed-phrase"}]""");
        });

        Change(VaultPath, vault =>
        {
            var name = EntryName.Of(vault.ReadEntries().Single(entry => entry.Title == "SIGNING"));

            switch (how)
            {
                case "the project's table":
                    ProjectTableEdit.Apply(vault, "shop", [new ProjectTableChange(ProjectTableChangeKind.SetValue, "SIGNING", "dev", key)]);
                    break;
                case "the item's page":
                    vault.EditItem(name, new ItemEdit { Fields = [new FieldEdit("SIGNING", "SIGNING", key)] });
                    break;
                case "the field alone":
                    vault.SetFields(name, [new FieldWrite("SIGNING", key)]);
                    break;
                default:
                    var store = new EnvStore(vault);
                    Assert.True(store.TryApply(store.Plan("shop", "dev", [new("SIGNING", key)]), out var rejection), rejection);
                    break;
            }
        });

        using var saved = Open();
        var written = saved.Fields(EntryName.Of(saved.ReadEntries().Single(entry => entry.Title == "SIGNING")))!.Single();
        Assert.Equal((FieldType.PrivateKey, true), (written.Type!.Value, written.IsProtected));
    }

    /// <summary>A value of the project's table that is no stricter than a Secret leaves the type a later keypaste gave.</summary>
    [Fact]
    public void An_unknown_type_stays_when_the_projects_table_writes_an_ordinary_value()
    {
        Change(VaultPath, vault => ProjectTableEdit.Apply(vault, "shop", [new ProjectTableChange(ProjectTableChangeKind.SetValue, "SIGNING", "dev", "made-up")]));
        ForeignEdit.InFile(VaultPath, _master, database => Own(database).CustomData.Set(_layoutKey, """[{"name":"SIGNING","type":"seed-phrase"}]"""));
        Change(VaultPath, vault => ProjectTableEdit.Apply(vault, "shop", [new ProjectTableChange(ProjectTableChangeKind.SetValue, "SIGNING", "dev", "other")]));

        Assert.Equal("other", ForeignEdit.Read(VaultPath, _master, database => Own(database).Strings.ReadSafe("SIGNING")));
        Assert.Contains("\"seed-phrase\"", ForeignEdit.Read(VaultPath, _master, database => Own(database).CustomData.Get(_layoutKey)), StringComparison.Ordinal);

        static PwEntry Own(PwDatabase database) => database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe("Title") == "SIGNING");
    }

    [Fact]
    public void An_unknown_part_of_a_projects_variable_comes_back_when_its_deletion_is_undone()
    {
        const string key = "SIGNING";
        Change(VaultPath, vault =>
        {
            ProjectTableEdit.Apply(vault, "shop", [new ProjectTableChange(ProjectTableChangeKind.SetValue, key, "dev", "made-up")]);
            ProjectRecords.Ensure(vault, "shop");
        });
        InRecord(record =>
        {
            var variables = record.Strings.ReadSafe("keypaste.variables");
            Assert.Contains($"\"field\":\"{key}\"", variables, StringComparison.Ordinal);
            record.Strings.Set("keypaste.variables", new ProtectedString(false, variables.Replace($"\"field\":\"{key}\"", $"\"later\":\"kept\",\"field\":\"{key}\"", StringComparison.Ordinal)));
        });

        Change(VaultPath, vault =>
        {
            var name = EntryName.Of(vault.ReadEntries().Single(entry => entry.Title == key));
            var found = vault.ReadFieldState(name, key)!;
            _clock.Advance(TimeSpan.FromSeconds(2));
            vault.EditItem(name, new ItemEdit { Fields = [new FieldEdit(key, null)] });
            var left = vault.ReadFieldState(name, key)!;
            _clock.Advance(TimeSpan.FromSeconds(2));
            Assert.True(vault.PutBackField(name, found, left));
        });

        Assert.Contains("\"later\":\"kept\"", Record(record => record.Strings.ReadSafe("keypaste.variables")), StringComparison.Ordinal);
    }

    /// <summary>A value put back comes with the type it had, stricter, looser or unknown, not the one its replacement was given.</summary>
    [Theory]
    [InlineData("private-key", _key, "ordinary words", FieldType.PrivateKey)]
    [InlineData("secret", "ordinary words", _key, FieldType.Secret)]
    [InlineData("seed-phrase", "ordinary words", _key, FieldType.Secret)]
    public void Undoing_a_replaced_value_brings_its_own_type_back(string type, string value, string other, FieldType reads)
    {
        ForeignEdit.InFile(VaultPath, _master, database =>
        {
            ItemIn(database).Strings.Set("Phrase", new ProtectedString(true, value));
            ItemIn(database).CustomData.Set(_layoutKey, $$"""[{"name":"Phrase","type":"{{type}}","guessed":true}]""");
        });

        Change(VaultPath, vault =>
        {
            var found = vault.ReadFieldState(_item, "Phrase")!;
            _clock.Advance(TimeSpan.FromSeconds(2));
            Assert.True(vault.SetFields(_item, [new FieldWrite("Phrase", other)]));
            var left = vault.ReadFieldState(_item, "Phrase")!;
            Assert.NotEqual(reads, vault.Fields(_item)!.Single(field => field.Name == "Phrase").Type);
            _clock.Advance(TimeSpan.FromSeconds(2));
            Assert.True(vault.PutBackField(_item, found, left));
        });

        using var saved = Open();
        Assert.Equal(value.ReplaceLineEndings("\n"), saved.ReadField(_item, "Phrase")!.ReplaceLineEndings("\n"));
        Assert.Equal(reads, saved.Fields(_item)!.Single(field => field.Name == "Phrase").Type);
        Assert.Contains($"\"{type}\"", Data(_layoutKey), StringComparison.Ordinal);
    }

    /// <summary>
    /// A version's private key comes back as one, unless somebody picked a looser type for that very value since: whether the type since is unknown,
    /// or was picked for another value, and whether the version kept its types or KeePassXC kept it without.
    /// </summary>
    [Theory]
    [InlineData("seed-phrase", _key, false, "private-key")]
    [InlineData("seed-phrase", "other words", false, "private-key")]
    [InlineData("secret", "other words", false, "private-key")]
    [InlineData("secret", "other words", true, "private-key")]
    [InlineData("secret", _key, false, "secret")]
    public void Restoring_a_version_brings_its_stricter_type(string since, string value, bool isStripped, string expected)
    {
        ForeignEdit.InFile(VaultPath, _master, database =>
        {
            ItemIn(database).Strings.Set("Phrase", new ProtectedString(true, _key));
            ItemIn(database).CustomData.Set(_layoutKey, """[{"name":"Phrase","type":"private-key"}]""");
        });
        AtLater(VaultPath, () => ForeignEdit.Apply(VaultPath, _master, _item.Title, _clock.GetUtcNow().UtcDateTime, entry =>
        {
            entry.Strings.Set("UserName", new ProtectedString(false, "kim"));

            if (isStripped)
            {
                KeePassXcModel.Wipe(entry.History.GetAt(entry.History.UCount - 1));
            }
        }));
        AtLater(VaultPath, () => ForeignEdit.Apply(VaultPath, _master, _item.Title, _clock.GetUtcNow().UtcDateTime, entry =>
        {
            entry.Strings.Set("Phrase", new ProtectedString(true, value));
            entry.CustomData.Set(_layoutKey, $$"""[{"name":"Phrase","type":"{{since}}"}]""");
        }));

        Change(VaultPath, vault => Assert.True(vault.RestoreRevision(_item, 1)));

        Assert.Contains($"\"{expected}\"", Data(_layoutKey), StringComparison.Ordinal);
        using var saved = Open();
        Assert.Equal(_key.ReplaceLineEndings("\n"), saved.ReadField(_item, "Phrase")!.ReplaceLineEndings("\n"));
    }

    /// <summary>A private key stored as a reference comes back as the key it reads as, whatever a guess, an unknown type or a pick for another value says today.</summary>
    [Theory]
    [InlineData("\"secret\",\"guessed\":true", _key)]
    [InlineData("\"seed-phrase\"", _key)]
    [InlineData("\"secret\"", "other words")]
    public void Restoring_a_value_stored_as_a_reference_brings_the_type_it_reads_as(string since, string value)
    {
        ForeignEdit.InFile(VaultPath, _master, database =>
        {
            ItemIn(database).Strings.Set("Phrase", new ProtectedString(true, _key));
            ItemIn(database).CustomData.Set(_layoutKey, """[{"name":"Phrase","type":"reference"}]""");
        });
        AtLater(VaultPath, () => ForeignEdit.Apply(VaultPath, _master, _item.Title, _clock.GetUtcNow().UtcDateTime, entry =>
        {
            entry.Strings.Set("Phrase", new ProtectedString(true, value));
            entry.CustomData.Set(_layoutKey, $$"""[{"name":"Phrase","type":{{since}}}]""");
        }));

        Change(VaultPath, vault => Assert.True(vault.RestoreRevision(_item, 0)));

        using var saved = Open();
        Assert.Equal(FieldType.PrivateKey, saved.Fields(_item)!.Single(field => field.Name == "Phrase").Type);
    }

    [Fact]
    public void An_unknown_part_of_a_fields_record_comes_back_with_the_version_that_had_it()
    {
        Set(_layoutKey, "\"name\":\"Phrase\"", "\"name\":\"Phrase\",\"later\":\"kept\"");
        AtLater(VaultPath, () => ForeignEdit.Apply(VaultPath, _master, _item.Title, _clock.GetUtcNow().UtcDateTime, entry =>
            entry.CustomData.Set(_layoutKey, entry.CustomData.Get(_layoutKey).Replace("\"later\":\"kept\",", string.Empty, StringComparison.Ordinal))));
        Assert.DoesNotContain("later", Data(_layoutKey), StringComparison.Ordinal);

        Change(VaultPath, vault => Assert.True(vault.RestoreRevision(_item, 0)));

        Assert.Contains("\"later\":\"kept\"", Data(_layoutKey), StringComparison.Ordinal);
    }

    /// <summary>Half a character, which JSON can write and no text holds, never keeps an item from being read.</summary>
    [Theory]
    [InlineData("keypaste.fields", """[{"name":"\ud800","type":"text"}]""")]
    [InlineData("keypaste.identity", """{"item":"\ud800","n":1,"in":[]}""")]
    [InlineData("keypaste.typed-for", """{"\ud800":{},"Phrase":{"agent":"\ud800","client":"c","on":"2026-12-01","check":"a.b"}}""")]
    [InlineData("keypaste.supplied-by", """[1]""")]
    public void Data_that_is_no_text_never_stops_an_item_from_being_read(string key, string held)
    {
        InItem(entry => entry.CustomData.Set(key, held));
        Change(VaultPath, vault =>
        {
            Assert.Equal(2, vault.Fields(_item)!.Count);
            Assert.Null(vault.TypedFor(_item, "Phrase"));
            Assert.Null(vault.SuppliedBy(_item, "Phrase"));
            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, Edit("Username")).Outcome);
        });
    }

    [Theory]
    [InlineData("\"n\":", "\"later\":\"kept\",\"n\":")]
    [InlineData("\"tag\":", "\"later\":\"kept\",\"tag\":")]
    public void An_unknown_part_of_an_items_links_stays_when_it_joins_another_stage(string from, string to)
    {
        Set(_linksKey, from, to);
        Change(VaultPath, vault => vault.AddTag(_item, "env:shop:prod"));
        Assert.Contains("\"later\":\"kept\"", Data(_linksKey), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_state_of_a_link_stays_when_the_item_joins_another_stage()
    {
        Set(_linksKey, "\"member\"", "\"later-state\"");
        Change(VaultPath, vault => vault.AddTag(_item, "env:shop:prod"));
        Assert.Contains("\"later-state\"", Data(_linksKey), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_part_of_a_project_stays_when_it_gets_another_stage()
    {
        InRecord(record =>
        {
            record.Strings.Set("keypaste.later", new ProtectedString(false, "kept field"));
            var stages = record.Strings.ReadSafe("keypaste.stages");
            Assert.Contains("\"name\":", stages, StringComparison.Ordinal);
            record.Strings.Set("keypaste.stages", new ProtectedString(false, stages.Replace("\"name\":", "\"later\":\"kept\",\"name\":", StringComparison.Ordinal)));
        });
        Change(VaultPath, vault => vault.AddTag(_item, "env:shop:prod"));

        var (field, held) = Record(record => (record.Strings.ReadSafe("keypaste.later"), record.Strings.ReadSafe("keypaste.stages")));
        Assert.Contains("prod", held, StringComparison.Ordinal);
        Assert.Equal("kept field", field);
        Assert.Contains("\"later\":\"kept\"", held, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"Phrase":[{"agent":"a","client":"c"}]}""")]
    [InlineData("""{"v":2,"fields":{}}""")]
    [InlineData("""["Phrase"]""")]
    public void Marks_in_another_shape_never_stop_the_item_from_being_read_or_edited(string marks)
    {
        InItem(entry => entry.CustomData.Set("keypaste.typed-for", marks));
        Change(VaultPath, vault =>
        {
            Assert.Null(vault.TypedFor(_item, "Phrase"));
            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("Phrase", "Words")] }).Outcome);
        });
        Assert.Equal(marks, Data("keypaste.typed-for"));
    }

    [Fact]
    public void Marks_in_another_shape_stay_when_another_field_is_marked()
    {
        InItem(entry => entry.CustomData.Set("keypaste.typed-for", """{"Phrase":{"agents":["a","b"],"check":"later"}}"""));
        Change(VaultPath, vault => vault.MarkTypedFor(_item, "Region", new TypedMark("claude", "Claude", new DateOnly(2026, 12, 1))));
        Assert.Contains("\"agents\"", Data("keypaste.typed-for"), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_part_of_a_mark_stays_when_another_field_is_marked_and_goes_when_its_own_is()
    {
        TypedMark mark = new("claude", "Claude", new DateOnly(2026, 12, 1));
        Change(VaultPath, vault => vault.MarkTypedFor(_item, "Phrase", mark));
        Set("keypaste.typed-for", "\"agent\":", "\"later\":\"kept\",\"agent\":");
        Change(VaultPath, vault => vault.MarkTypedFor(_item, "Region", mark));
        Assert.Contains("\"later\":\"kept\"", Data("keypaste.typed-for"), StringComparison.Ordinal);

        Change(VaultPath, vault =>
        {
            Assert.Equal(mark, vault.TypedFor(_item, "Phrase"));
            vault.MarkTypedFor(_item, "Phrase", mark);
        });
        Assert.DoesNotContain("later", Data("keypaste.typed-for"), StringComparison.Ordinal);
    }

    /// <summary>An unknown state asks here, and once the person says what it is, that is what is written.</summary>
    [Fact]
    public void An_unknown_state_of_a_link_asks_until_the_person_confirms()
    {
        Set(_linksKey, "\"member\"", "\"always\"");
        using (var vault = Open())
        {
            Assert.Equal(StageMembership.Asks, Assert.Single(ProjectMemberships.Read(vault).PlacesOf(vault.Find(_item)!.Uuid!)).Membership);
        }

        Change(VaultPath, vault => Assert.True(vault.ConfirmMemberships(_item)));
        Assert.Contains("\"state\":\"member\"", Data(_linksKey), StringComparison.Ordinal);
        Assert.DoesNotContain("always", Data(_linksKey), StringComparison.Ordinal);
    }

    /// <summary>A merge joins every key it doesn't know, so one this version writes that isn't named there would be joined as a later one's.</summary>
    [Fact]
    public void Every_key_this_version_writes_in_custom_data_is_a_known_one()
    {
        const BindingFlags constants = BindingFlags.NonPublic | BindingFlags.Static;
        var interop = typeof(Vault).Assembly.GetType("Keypaste.Core.Internal.KeePassInterop", throwOnError: true)!;
        var known = (IReadOnlySet<string>)interop.GetField("_knownData", constants)!.GetValue(null)!;
        string[] fields = ["keypaste.", "keypaste.password", "keypaste.keyfile"];

        Assert.DoesNotContain(
            interop.GetFields(constants).Where(field => field.IsLiteral).Select(field => field.GetRawConstantValue()).OfType<string>(),
            key => key.StartsWith("keypaste.", StringComparison.Ordinal) && !key.StartsWith("keypaste.env-", StringComparison.Ordinal) && !fields.Contains(key) && !known.Contains(key));
    }

    [Fact]
    public void Unknown_data_on_an_item_and_an_unknown_kind_stay_when_the_item_is_edited()
    {
        InItem(entry =>
        {
            entry.CustomData.Set("keypaste.later", "kept");
            entry.CustomData.Set("keypaste.kind", "passport");
        });
        Change(VaultPath, vault => vault.EditItem(_item, Edit("Region")));
        Assert.Equal("kept", Data("keypaste.later"));
        Assert.Equal("passport", Data("keypaste.kind"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unknown_data_on_an_item_stays_when_two_copies_that_changed_it_are_merged(bool addedInVault)
    {
        File.Copy(VaultPath, CopyPath);
        var (added, other) = addedInVault ? (VaultPath, CopyPath) : (CopyPath, VaultPath);
        AtLater(added, () => ForeignEdit.Apply(added, _master, _item.Title, _clock.GetUtcNow().UtcDateTime, entry => entry.CustomData.Set("keypaste.later", "kept")));
        Change(other, vault => vault.EditItem(_item, Edit("Username")));
        Merge();
        Assert.Equal("kept", Data("keypaste.later"));
    }

    private static readonly EntryName _database = new(string.Empty, "database");

    private void AddDatabase(bool? follows, string url = "postgresql://{S:Host}") => Change(VaultPath, vault => vault.CreateEntry(
        new VaultEntry { Title = _database.Title, Kind = ItemKind.Database },
        [new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false), new FieldWrite(IndexedEntry.HostField, "db", Protect: false), new FieldWrite(DatabaseEngines.UrlField, url, Protect: true)],
        [], totp: null, addressFollows: follows));

    private static void SetUrl(Vault vault, string url, bool? follows) =>
        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_database, new ItemEdit { Fields = [new FieldEdit(DatabaseEngines.UrlField, DatabaseEngines.UrlField, url)], AddressFollowsFields = follows }).Outcome);

    /// <summary>What a person said of a database's address stays with that address: a merge that takes another copy's address takes nothing said of this one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_was_said_of_an_address_never_joins_another_one_in_a_merge(bool saidInVault)
    {
        AddDatabase(follows: null);
        File.Copy(VaultPath, CopyPath);
        var (said, other) = saidInVault ? (VaultPath, CopyPath) : (CopyPath, VaultPath);
        Change(said, vault => SetUrl(vault, "jdbc:postgresql://db", follows: false));
        Change(other, vault => SetUrl(vault, "postgresql://other", follows: null));
        Merge();

        using var merged = Open();
        Assert.Equal("postgresql://other", merged.ReadField(_database, DatabaseEngines.UrlField));
        Assert.Null(merged.AddressFollowsFields(_database));
        Assert.Equal(DatabaseLead.Undecided, DatabaseItem.Read(merged, _database)!.Lead);
    }

    /// <summary>A version KeePassXC kept says nothing of its address, so restoring it leaves nothing said of the address restored.</summary>
    [Fact]
    public void Restoring_a_version_brings_nothing_said_of_a_later_address()
    {
        AddDatabase(follows: null, "postgresql://other");
        Change(VaultPath, vault => SetUrl(vault, "jdbc:postgresql://db", follows: false));
        AtLater(VaultPath, () => ForeignEdit.Apply(VaultPath, _master, _database.Title, _clock.GetUtcNow().UtcDateTime, entry =>
        {
            foreach (var key in entry.History.GetAt(0).CustomData.Select(item => item.Key).ToList())
            {
                entry.History.GetAt(0).CustomData.Remove(key);
            }
        }));
        Change(VaultPath, vault => Assert.True(vault.RestoreRevision(_database, vault.ReadHistory(_database)!.Count - 1)));

        using var restored = Open();
        Assert.Equal("postgresql://other", restored.ReadField(_database, DatabaseEngines.UrlField));
        Assert.Null(restored.AddressFollowsFields(_database));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unknown_data_of_the_vault_stays_when_a_copy_that_saved_a_search_is_merged(bool addedInVault)
    {
        File.Copy(VaultPath, CopyPath);
        var (added, other) = addedInVault ? (VaultPath, CopyPath) : (CopyPath, VaultPath);
        AtLater(added, () => ForeignEdit.InFile(added, _master, database =>
        {
            database.RootGroup.CustomData.Set("keypaste.later", "kept");
            database.RootGroup.LastModificationTime = _clock.GetUtcNow().UtcDateTime;
        }));
        Change(other, vault => vault.WriteSmartGroups([new SmartGroup("one", "Mine", [new SmartCondition(SmartRule.TagIs, "a")])]));
        Merge();
        Assert.Equal("kept", ForeignEdit.Read(VaultPath, _master, database => database.RootGroup.CustomData.Get("keypaste.later")));
    }

    [Fact]
    public void Records_of_an_unknown_group_of_keypastes_stay_and_are_never_items()
    {
        ForeignEdit.InFile(VaultPath, _master, database =>
        {
            var own = database.RootGroup.FindCreateGroup(".keypaste", true);
            PwEntry record = new(true, true);
            record.Strings.Set("Title", new ProtectedString(false, "later record"));
            record.Strings.Set("payload", new ProtectedString(true, "made up"));
            own.FindCreateGroup("later", true).AddEntry(record, true);
        });
        Change(VaultPath, vault =>
        {
            Assert.DoesNotContain(vault.ReadEntries(), entry => entry.Title == "later record");
            vault.EditItem(_item, Edit("Region"));
        });
        Assert.Equal("made up", ForeignEdit.Read(VaultPath, _master, database =>
            database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe("Title") == "later record").Strings.ReadSafe("payload")));
    }

    /// <summary>A later keypaste upgraded the file while this one holds the vault open: nothing here is written over it.</summary>
    [Theory]
    [InlineData("save")]
    [InlineData("merge")]
    [InlineData("reload")]
    public void A_file_a_later_keypaste_upgraded_meanwhile_is_left_as_it_is(string how)
    {
        using var open = Open();
        open.EditItem(_item, Edit("Region"));
        AtLater(VaultPath, () => ForeignEdit.InFile(VaultPath, _master, database => database.RootGroup.CustomData.Set("keypaste.format", "2")));
        var file = File.ReadAllBytes(VaultPath);

        var thrown = Xunit.Record.Exception(() =>
        {
            switch (how)
            {
                case "save":
                    open.Save();
                    break;
                case "merge":
                    Assert.Equal(VaultMergeSaveOutcome.FormatTooNew, open.MergeAnotherSave().Outcome);
                    break;
                default:
                    open.Reload().Dispose();
                    break;
            }
        });

        Assert.Equal(file, File.ReadAllBytes(VaultPath));
        Assert.Equal("us", open.ReadField(_item, "Region"));
        Assert.True(thrown is null or VaultException, thrown?.ToString());
        Assert.True(how != "reload" || thrown is VaultFormatTooNewException, thrown?.ToString());
    }

    [Fact]
    public void A_conflicted_copy_a_later_keypaste_wrote_stays_where_it_is()
    {
        File.Copy(VaultPath, CopyPath);
        AtLater(CopyPath, () => ForeignEdit.InFile(CopyPath, _master, database => database.RootGroup.CustomData.Set("keypaste.format", "2")));
        var file = File.ReadAllBytes(CopyPath);

        using (var open = Open())
        {
            Assert.Equal(VaultMergeSaveOutcome.FormatTooNew, open.MergeConflictedCopy(CopyPath, save: true).Outcome);
        }

        Assert.Equal(file, File.ReadAllBytes(CopyPath));
    }

    /// <summary>OneDrive's and iCloud's names for a copy can be another vault's own, so a later keypaste's file is a copy only when it holds this vault.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_a_later_keypaste_wrote_is_a_conflicted_copy_only_of_its_own_vault(bool sameVault)
    {
        var path = Path.Combine(_directory, "vault-laptop.kdbx");

        if (sameVault)
        {
            File.Copy(VaultPath, path);
        }
        else
        {
            using var another = ClaimedVault.Create(path, _master, _clock);
            another.Save();
        }

        ForeignEdit.InFile(path, _master, database => database.RootGroup.CustomData.Set("keypaste.format", "2"));
        using var open = Open();
        ConflictedCopies copies = new();
        copies.Look(open);

        Assert.Equal(sameVault ? [path] : [], copies.Found);
        Assert.Equal(sameVault ? VaultMergeSaveOutcome.FormatTooNew : VaultMergeSaveOutcome.AnotherVault, open.MergeConflictedCopy(path, save: false).Outcome);
    }

    [Fact]
    public void Another_vault_a_later_keypaste_wrote_at_this_ones_path_is_another_vault()
    {
        using var open = Open();
        var path = Path.Combine(_directory, "another.kdbx");

        using (var another = ClaimedVault.Create(path, _master, _clock))
        {
            another.Save();
        }

        ForeignEdit.InFile(path, _master, database => database.RootGroup.CustomData.Set("keypaste.format", "2"));
        File.Copy(path, VaultPath, overwrite: true);

        Assert.Equal(VaultMergeSaveOutcome.AnotherVault, open.MergeAnotherSave().Outcome);
    }

    private static ItemEdit Edit(string what) => what switch
    {
        "Username" => new ItemEdit { Username = "kim" },
        "Region" => new ItemEdit { Fields = [new FieldEdit("Region", "Region", "us")] },
        _ => new ItemEdit { Fields = [new FieldEdit(null, "Added", "new", Protect: false, Type: FieldType.Text)] },
    };

    private void LaterType() => Set(_layoutKey, "\"type\":\"secret\"", "\"type\":\"seed-phrase\"");

    private void Set(string key, string from, string to) => InItem(entry =>
    {
        var held = entry.CustomData.Get(key);
        Assert.Contains(from, held, StringComparison.Ordinal);
        entry.CustomData.Set(key, held.Replace(from, to, StringComparison.Ordinal));
    });

    private void InItem(Action<PwEntry> edit) => ForeignEdit.InFile(VaultPath, _master, database => edit(ItemIn(database)));

    private string Data(string key) => ForeignEdit.Read(VaultPath, _master, database => ItemIn(database).CustomData.Get(key)) ?? string.Empty;

    private static PwEntry ItemIn(PwDatabase database) => database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe("Title") == _item.Title);

    private void InRecord(Action<PwEntry> edit) => ForeignEdit.InFile(VaultPath, _master, database => edit(RecordIn(database)));

    private T Record<T>(Func<PwEntry, T> read) => ForeignEdit.Read(VaultPath, _master, database => read(RecordIn(database)));

    private static PwEntry RecordIn(PwDatabase database) => database.RootGroup.GetEntries(true).Single(entry => entry.Strings.Exists("keypaste.project"));

    private void AtLater(string path, Action edit)
    {
        Assert.True(File.Exists(path));
        _clock.Advance(TimeSpan.FromMinutes(1));
        edit();
    }

    private Vault Open() => ClaimedVault.Open(VaultPath, _master, _clock);

    private void Change(string path, Action<Vault> change)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        using var vault = ClaimedVault.Open(path, _master, _clock);
        _ = VaultUpgrade.Run(vault);
        change(vault);
        vault.Save();
    }

    private void Merge()
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        using var open = Open();
        Assert.Equal(VaultMergeSaveOutcome.Saved, open.MergeConflictedCopy(CopyPath, save: true).Outcome);
    }
}
