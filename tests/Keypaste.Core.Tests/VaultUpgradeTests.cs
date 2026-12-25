using System.Text;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The vault upgrade converts every shape keypaste 1.0.2 wrote, once and again whenever one comes back, keeping a copy first.</summary>
[Trait("Level", "Integration")]
public sealed class VaultUpgradeTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-upgrade-").FullName;
    private readonly string _path;

    public VaultUpgradeTests() => _path = UpgradeFixture.Copy(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void An_earlier_vault_needs_the_upgrade_and_keeps_its_shapes_until_it_runs()
    {
        using var vault = ClaimedVault.Open(_path, UpgradeFixture.Password);

        Assert.True(VaultUpgrade.MustConvert(vault));
        Assert.Equal(0, vault.FormatVersion);
        Assert.Null(UpgradeFixture.FormatIn(_path));

        // Unconverted, a retired token is no type this build knows: it counts as a guessed Secret, never as Note.
        Assert.Equal(new EntryField("Memo", false, false) { Type = FieldType.Secret, IsTypeGuessed = true }, vault.Fields(UpgradeFixture.Stripe)!.Single(field => field.Name == "Memo"));
    }

    [Fact]
    public void The_upgrade_keeps_a_copy_then_converts_every_shape_and_writes_the_version()
    {
        var project = ProjectIdsBefore();
        var before = File.ReadAllBytes(_path);

        VaultUpgradeReport report;
        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            report = VaultUpgrade.Run(vault)!;
        }

        // The copy is the file as it was, kept apart from rotation.
        Assert.NotNull(report.Backup);
        Assert.Equal(before, File.ReadAllBytes(report.Backup!.Path));
        Assert.True(VaultBackups.List(_path).Single(backup => backup.Path == report.Backup.Path).KeptApart);
        Assert.Equal(VaultFormat.Written, UpgradeFixture.FormatIn(_path));
        Assert.Equal(5, report.VariablesSplit);

        // No retired token is left, in any item or revision.
        Assert.DoesNotContain(UpgradeFixture.Layouts(_path), layout => layout.Contains("\"hidden\"", StringComparison.Ordinal) || layout.Contains("\"multiline\"", StringComparison.Ordinal));

        using var upgraded = ClaimedVault.Open(_path, UpgradeFixture.Password);
        Assert.False(VaultUpgrade.MustConvert(upgraded));

        var stripe = upgraded.Fields(UpgradeFixture.Stripe)!.ToDictionary(field => field.Name);
        Assert.Equal((FieldType.Secret, false), (stripe["TOKEN"].Type!.Value, stripe["TOKEN"].IsTypeGuessed));
        Assert.Equal((FieldType.Note, false), (stripe["Memo"].Type!.Value, stripe["Memo"].IsTypeGuessed));

        // A plain value whose shape proves no type shown in the clear is guessed Secret, safe-first.
        Assert.Equal((FieldType.Secret, true), (stripe["Region"].Type!.Value, stripe["Region"].IsTypeGuessed));
        Assert.Equal((FieldType.OneTimeCode, true), (stripe["GitHub 2FA"].Type!.Value, stripe["GitHub 2FA"].IsTypeGuessed));
        Assert.Equal(["cert.pem"], upgraded.Attachments(UpgradeFixture.Stripe)!.Select(attachment => attachment.Name));

        // Each variable is its own item in env/shop, titled with its name, typed and tagged into its stage; the home items are in the Trash.
        Assert.Null(upgraded.Find(UpgradeFixture.Home));
        Assert.Null(upgraded.Find(UpgradeFixture.ProdHome));
        Assert.Equal(2, upgraded.ReadRecycled().Count(recycled => recycled.Title.StartsWith(".env", StringComparison.Ordinal)));
        Assert.Equal(["env:shop"], upgraded.Tags(new EntryName("env/shop", "API_KEY")));
        Assert.Equal(["env:shop"], upgraded.Tags(new EntryName("env/shop", "api_url")));
        Assert.Equal(["env:shop:prod"], upgraded.Tags(new EntryName("env/shop", "API_KEY (2)")));
        Assert.Equal("sk-prod-1", upgraded.ReadField(new EntryName("env/shop", "API_KEY (2)"), "API_KEY"));
        Assert.Equal(FieldType.OneTimeCode, upgraded.Fields(new EntryName("env/shop", "GITHUB_2FA"))!.Single().Type);
        Assert.Equal(FieldType.Secret, upgraded.Fields(new EntryName("env/shop", "API_KEY"))!.Single().Type);

        // A run gets the same environment, but the setup key, which now gives only its current code.
        var dev = EnvResolution.Resolve(upgraded, "shop", "dev", TimeProvider.System).Variables.ToDictionary(variable => variable.Key, variable => variable.Value);
        Assert.Equal(UpgradeFixture.DevBefore.Keys.Order(StringComparer.Ordinal), dev.Keys.Order(StringComparer.Ordinal));
        Assert.All(UpgradeFixture.DevBefore.Where(pair => pair.Key != "GITHUB_2FA"), pair => Assert.Equal(pair.Value, dev[pair.Key]));
        Assert.Matches("^[0-9]{6}$", dev["GITHUB_2FA"]);
        Assert.Equal("sk-prod-1", EnvResolution.Resolve(upgraded, "shop", "prod", TimeProvider.System).Variables.Single().Value);

        // Variable IDs, a .env.keypaste's references by ID and by name, an import's undo record and a kp:/// reference follow the moved variables.
        var record = ProjectRecords.Find(upgraded, "shop")!;
        Assert.Equal(project.Id, record.Id);
        var apiKey = upgraded.Find(new EntryName("env/shop", "API_KEY"))!.Uuid!;
        Assert.Equal(project.ApiKeyId, record.VariableId(apiKey, "API_KEY"));
        Assert.Equal(project.ApiUrlId, record.VariableId(upgraded.Find(new EntryName("env/shop", "api_url"))!.Uuid, "api_url"));

        Assert.True(EnvReferenceFile.TryParse(Encoding.UTF8.GetBytes($"KEY=kp://shop/API_KEY?id={project.ApiKeyId}\nURL=kp://shop/api_url?id={project.ApiUrlId}\nDB=kp://shop/dev/DATABASE_URL\n"), out var document));
        var resolved = EnvReferenceResolution.Resolve(upgraded, EnvReferenceFile.WithStage(document, "shop", "dev"), TimeProvider.System);
        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        Assert.Equal(
            ["KEY=sk-live-1", "URL=https://api.shop.example", "DB=postgres://shop:pw@db.example/shop"],
            resolved.Variables.Select(variable => $"{variable.Key}={variable.Value}"));

        Assert.Equal(FieldReferences.To(new EntryName("env/shop", "API_KEY") { Uuid = apiKey }, "API_KEY"), upgraded.ReadField(UpgradeFixture.Deploy, "SHOP_KEY"));
    }

    [Fact]
    public void Every_open_converts_a_shape_another_device_brought_back_without_a_second_kept_copy()
    {
        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            Assert.NotNull(VaultUpgrade.Run(vault));
        }

        var kept = VaultBackups.List(_path).Count(backup => backup.KeptApart);
        UpgradeFixture.WriteLayout(_path, UpgradeFixture.Stripe.Title, $"[{UpgradeFixture.Multiline("Region", "eu")}]");

        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            Assert.False(VaultUpgrade.MustConvert(vault));
            var report = VaultUpgrade.Run(vault);
            Assert.NotNull(report);
            Assert.Null(report.Backup);
            Assert.Equal(FieldType.Note, vault.Fields(UpgradeFixture.Stripe)!.Single(field => field.Name == "Region").Type);
        }

        Assert.Equal(kept, VaultBackups.List(_path).Count(backup => backup.KeptApart));

        // With nothing left to convert, an open writes nothing.
        var settled = File.ReadAllBytes(_path);
        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            Assert.Null(VaultUpgrade.Run(vault));
        }

        Assert.Equal(settled, File.ReadAllBytes(_path));
    }

    [Fact]
    public void A_vault_keypaste_creates_carries_the_current_version_and_needs_no_upgrade()
    {
        var path = Path.Combine(_directory, "new.kdbx");
        using (var vault = ClaimedVault.Create(path, "pw"))
        {
            vault.Save();
        }

        Assert.Equal(VaultFormat.Written, ForeignEdit.Read(path, "pw", database => database.RootGroup.CustomData.Get("keypaste.format")));
        using var reopened = ClaimedVault.Open(path, "pw");
        Assert.Null(VaultUpgrade.Run(reopened));
    }

    [Theory]
    [InlineData("2")]
    [InlineData("one")]
    public void A_vault_a_newer_keypaste_wrote_is_refused_by_every_open(string version)
    {
        UpgradeFixture.WriteFormat(_path, version);

        Assert.Throws<VaultFormatTooNewException>(() => ClaimedVault.Open(_path, UpgradeFixture.Password).Dispose());
        Assert.Throws<VaultFormatTooNewException>(() => Vault.OpenReadOnly(_path, UpgradeFixture.Password).Dispose());
    }

    [Fact]
    public void A_home_item_holding_more_than_its_variables_keeps_the_rest_and_its_tag()
    {
        ForeignEdit.Apply(_path, UpgradeFixture.Password, UpgradeFixture.Home.Title, DateTime.UtcNow, entry =>
            entry.Strings.Set(KeePassLib.PwDefs.NotesField, new KeePassLib.Security.ProtectedString(false, "how to rotate these")));

        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            VaultUpgrade.Run(vault);
        }

        using var upgraded = ClaimedVault.Open(_path, UpgradeFixture.Password);
        var kept = new EntryName("env/shop", ".env (before 1.1.0)");
        Assert.Equal("how to rotate these", upgraded.Find(kept)!.Notes);
        Assert.Empty(upgraded.Fields(kept)!);
        Assert.Equal(UpgradeFixture.DevBefore.Keys.Order(StringComparer.Ordinal), EnvResolution.Resolve(upgraded, "shop", "dev", TimeProvider.System).Variables.Select(variable => variable.Key).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The folder file 1.0.2's <c>project export shop</c> sealed, as it printed it, verifies and loads the whole stage after the upgrade
    /// unchanged: a folder's file holds only its project's ID and references by variable ID or name, which the split keeps, so it needs no rewrite.
    /// </summary>
    [Fact]
    public void The_folder_file_102_sealed_still_verifies_and_loads_every_variable_after_the_upgrade()
    {
        var exported = Encoding.UTF8.GetBytes("[shop id=dq9ri2fn]\n# keypaste-seal: 1 m44ewhqx 2tW_pd55E75oHF9sYJFNQg6ciPcrhqBtGaQ_v5MlL2I\n");

        using var vault = ClaimedVault.Open(_path, UpgradeFixture.Password);
        VaultUpgrade.Run(vault);

        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(exported, out var file, out var problem));
        Assert.Equal(EnvSealCheck.Verified, file!.TryVerify(vault, out var verified, out problem));
        var dev = verified!.Resolve(vault, "dev", TimeProvider.System).Variables.ToDictionary(variable => variable.Key, variable => variable.Value);
        Assert.Equal(UpgradeFixture.DevBefore.Keys.Order(StringComparer.Ordinal), dev.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("https://api.shop.example", dev["api_url"]);
    }

    [Fact]
    public void A_lower_case_variable_on_any_other_item_in_the_projects_folder_moves_at_the_upgrade_and_only_then()
    {
        var shared = new EntryName("env/shop", "shared");
        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = shared.GroupPath, Title = shared.Title, Username = "deploy" });
            Assert.True(vault.SetFields(shared, [new FieldWrite("region", "eu-west-1"), new FieldWrite("SHARED_TOKEN", "st-1")]));
            vault.AddTag(shared, "env:shop");
            vault.Save();
        }

        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            VaultUpgrade.Run(vault);
        }

        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            Assert.Equal(["SHARED_TOKEN"], vault.Fields(shared)!.Select(field => field.Name));
            Assert.Equal("eu-west-1", vault.ReadField(new EntryName("env/shop", "region"), "region"));
            var dev = EnvResolution.Resolve(vault, "shop", "dev", TimeProvider.System).Variables.Select(variable => variable.Key).ToList();
            Assert.Contains("region", dev);
            Assert.Contains("SHARED_TOKEN", dev);

            // Once upgraded, a lower-case field on such an item is the person's own and stays where it is.
            Assert.True(vault.SetFields(shared, [new FieldWrite("zone", "a")]));
            vault.Save();
            VaultUpgrade.Run(vault);
            Assert.Contains("zone", vault.Fields(shared)!.Select(field => field.Name));
        }
    }

    /// <summary>A home variable typed Text and since protected in KeePassXC stays protected on its own item, as a guessed Secret.</summary>
    [Fact]
    public void A_protected_value_typed_as_shown_stays_protected_as_a_guessed_secret()
    {
        var fingerprint = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("postgres://shop:pw@db.example/shop"))[..16]);
        UpgradeFixture.WriteLayout(_path, UpgradeFixture.Home.Title, $$"""[{"name":"DATABASE_URL","type":"text","fingerprint":"{{fingerprint}}"}]""");

        using var vault = ClaimedVault.Open(_path, UpgradeFixture.Password);
        VaultUpgrade.Run(vault);

        Assert.Equal(new EntryField("DATABASE_URL", true, false) { Type = FieldType.Secret, IsTypeGuessed = true }, vault.Fields(new EntryName("env/shop", "DATABASE_URL"))!.Single());
    }

    /// <summary>A 1.0.2 peer writing a variable the stage already has back onto a home item: the variable's item takes the newer value, the older kept in its history.</summary>
    [Fact]
    public void A_variable_a_peer_wrote_back_onto_a_home_item_is_listed_and_goes_into_its_own_item_when_taken()
    {
        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            VaultUpgrade.Run(vault);
        }

        ForeignEdit.InFile(_path, UpgradeFixture.Password, database =>
        {
            var shop = database.RootGroup.GetEntries(true).First(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "API_KEY").ParentGroup;
            var home = new PwEntry(true, true);
            home.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
            home.Strings.Set("API_KEY", new ProtectedString(true, "sk-live-2"));
            home.Tags.Add("env:shop");
            shop.AddEntry(home, true);
        });

        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            VaultUpgrade.Run(vault);
            Assert.Equal("sk-live-1", vault.ReadField(new EntryName("env/shop", "API_KEY"), "API_KEY"));
            Assert.Equal("sk-live-2", Assert.Single(vault.EnvDifferences()).EnvValue);
            Assert.Equal(1, vault.TakeAllEnvDifferences());
            vault.Save();
        }

        using var upgraded = ClaimedVault.Open(_path, UpgradeFixture.Password);
        var item = new EntryName("env/shop", "API_KEY");
        Assert.Equal("sk-live-2", upgraded.ReadField(item, "API_KEY"));
        Assert.Contains("sk-live-1", ForeignEdit.Read(_path, UpgradeFixture.Password, database =>
            database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "API_KEY" && entry.ParentGroup.Name == "shop")
                .History.Select(revision => revision.Strings.ReadSafe("API_KEY")).ToList()));
        Assert.Null(upgraded.Find(new EntryName("env/shop", "API_KEY (3)")));
        var dev = EnvResolution.Resolve(upgraded, "shop", "dev", TimeProvider.System);
        Assert.Equal(EnvOutcome.Resolved, dev.Outcome);
        Assert.Equal("sk-live-2", dev.Variables.Single(variable => variable.Key == "API_KEY").Value);
    }

    /// <summary>With the vault's Trash off, an emptied home item stays where it is, out of every stage and retitled, so nothing is deleted.</summary>
    [Fact]
    public void With_the_trash_off_an_emptied_home_item_stays_untagged_and_retitled()
    {
        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            vault.SetRecyclesDeletedEntries(false);
            vault.Save();
        }

        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            VaultUpgrade.Run(vault);
        }

        using var upgraded = ClaimedVault.Open(_path, UpgradeFixture.Password);
        var kept = new EntryName("env/shop", ".env (before 1.1.0)");
        Assert.Equal("sk-live-1", upgraded.ReadField(kept, "API_KEY"));
        Assert.Empty(upgraded.Tags(kept)!);
        Assert.Empty(upgraded.Tags(new EntryName("env/shop", ".env.prod (before 1.1.0)"))!);
        Assert.Equal("sk-live-1", EnvResolution.Resolve(upgraded, "shop", "dev", TimeProvider.System).Variables.Single(variable => variable.Key == "API_KEY").Value);
    }

    /// <summary>A reload of a file a 1.0.2 peer saved during the session converts what it brought back, as the unlock did.</summary>
    [Fact]
    public void A_reload_converts_what_a_peer_wrote_during_the_session()
    {
        using var vault = ClaimedVault.Open(_path, UpgradeFixture.Password);
        VaultUpgrade.Run(vault);
        UpgradeFixture.WriteLayout(_path, UpgradeFixture.Stripe.Title, $"[{UpgradeFixture.Multiline("Region", "eu")}]");

        using var reloaded = vault.Reload();

        Assert.Equal(VaultSaveStatus.Saved, reloaded.SaveState().Status);
        Assert.Equal(new EntryField("Region", false, false) { Type = FieldType.Note }, reloaded.Fields(UpgradeFixture.Stripe)!.Single(field => field.Name == "Region"));
    }

    /// <summary>A reload that finds the first upgrade, which an unlock asks about, writes nothing.</summary>
    [Fact]
    public void A_reload_never_writes_the_first_upgrade()
    {
        var earlier = File.ReadAllBytes(_path);
        using var vault = ClaimedVault.Open(_path, UpgradeFixture.Password);
        VaultUpgrade.Run(vault);
        File.WriteAllBytes(_path, earlier);

        using var reloaded = vault.Reload();

        Assert.Equal(VaultSaveStatus.Unsaved, reloaded.SaveState().Status);
        Assert.Equal(earlier, File.ReadAllBytes(_path));
    }

    /// <summary>
    /// A merge with a file from before the upgrade put back saves the upgrade with what it takes from the open copy, whose person agreed to it;
    /// one that takes nothing leaves the file as it is.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_merge_with_a_file_from_before_the_upgrade_saves_it_only_with_something_from_the_open_copy(bool takes)
    {
        var path = Path.Combine(_directory, "earlier.kdbx");
        using (var made = ClaimedVault.Create(path, UpgradeFixture.Password))
        {
            made.AddEntry(new VaultEntry { Title = "site", Password = "x" });
            made.Save();
        }

        ForeignEdit.InFile(path, UpgradeFixture.Password, database => database.RootGroup.CustomData.Remove(VaultFormat.Key));
        var earlier = File.ReadAllBytes(path);
        using var vault = ClaimedVault.Open(path, UpgradeFixture.Password);
        Assert.True(VaultUpgrade.AsksFirst(vault));
        VaultUpgrade.Run(vault);

        if (takes)
        {
            vault.AddEntry(new VaultEntry { Title = "mine", Password = "y" });
            vault.Save();
        }

        File.WriteAllBytes(path, earlier);

        var merged = vault.MergeAnotherSave();
        using var copy = merged.Copy!;

        Assert.Equal(takes ? VaultMergeSaveOutcome.Saved : VaultMergeSaveOutcome.Updated, merged.Outcome);
        Assert.Equal(takes ? VaultSaveStatus.Saved : VaultSaveStatus.Unsaved, copy.SaveState().Status);
        Assert.Equal(!takes, earlier.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
    }

    /// <summary>A reload whose conversion cannot be saved still gives what the file holds, and says it is unsaved.</summary>
    [Fact]
    public void A_reload_that_cannot_save_what_it_converted_gives_it_unsaved()
    {
        using var vault = ClaimedVault.Open(_path, UpgradeFixture.Password);
        VaultUpgrade.Run(vault);
        UpgradeFixture.WriteLayout(_path, UpgradeFixture.Stripe.Title, """[{"name":"Region","type":"multiline"}]""");
        vault.AddBeforeEachSave(_ => throw new VaultException("There is not enough space on the disk."));

        using var reloaded = vault.Reload();

        Assert.Equal(VaultSaveStatus.Unsaved, reloaded.SaveState().Status);
        Assert.Equal(FieldType.Note, reloaded.Fields(UpgradeFixture.Stripe)!.Single(field => field.Name == "Region").Type);
    }

    /// <summary>The upgrade hides no note the person typed, whatever 1.0.2 masked: not on the item, in its versions or on a variable's own item. One it only guesses stays hidden, unless its name holds no secret.</summary>
    [Fact]
    public void A_typed_note_102_masked_is_readable_after_the_upgrade_and_search_finds_it()
    {
        var path = UpgradeFixture.CopyNotes(_directory);
        EntryName router = new("home", "Router");

        using (var vault = ClaimedVault.Open(path, UpgradeFixture.Password))
        {
            Assert.NotNull(VaultUpgrade.Run(vault));
        }

        using var upgraded = ClaimedVault.Open(path, UpgradeFixture.Password);
        Assert.Equal(["Steps"], Hidden(upgraded, router));
        Assert.All(upgraded.Fields(router)!, field => Assert.Equal(FieldType.Note, field.Type));
        Assert.False(upgraded.NotesField(router)!.IsMarkedHidden);

        var versions = upgraded.ReadHistory(router)!.SelectMany(version => version.CustomFields).Where(field => field.Name == "Recovery").ToList();
        Assert.Contains(versions, field => field.IsProtected);
        Assert.All(versions, field => Assert.Equal((FieldType.Note, false), (field.Type!.Value, FieldTypes.StartsHidden(field, ItemKind.None))));

        Assert.Empty(Hidden(upgraded, new EntryName("env/shop", "RELEASE_NOTES")));
        Assert.Equal(["BANNER"], Hidden(upgraded, new EntryName("env/shop", "BANNER")));

        Assert.Single(upgraded.SearchShown("\"fourth recovery line\""));
        Assert.Empty(upgraded.SearchShown("\"first step\""));
        Assert.Single(upgraded.SearchShown("\"first release line\""));
        Assert.Single(upgraded.SearchShown("\"first plan line\""));
        Assert.Single(upgraded.SearchShown("\"first street line\""));
    }

    /// <summary>1.0.2 stopped showing a Multi-line field once another app changed its value; as a Note it is readable either way.</summary>
    [Theory]
    [InlineData("eu")]
    [InlineData("us")]
    public void A_multiline_field_is_readable_after_the_upgrade_whether_or_not_another_app_changed_its_value(string typed)
    {
        UpgradeFixture.WriteLayout(_path, UpgradeFixture.Stripe.Title, $"[{UpgradeFixture.Multiline("Region", typed)}]");

        using var vault = ClaimedVault.Open(_path, UpgradeFixture.Password);
        VaultUpgrade.Run(vault);

        Assert.Equal((FieldType.Note, false), vault.Fields(UpgradeFixture.Stripe)!.Where(field => field.Name == "Region").Select(field => (field.Type!.Value, field.IsMarkedHidden)).Single());
    }

    /// <summary>A 1.0.2 peer that writes a variable back onto the home item, where the person hid it: its own item takes the value and the hide.</summary>
    [Fact]
    public void A_hidden_note_written_back_onto_a_home_item_is_hidden_on_its_own_item_when_taken()
    {
        EntryName own = new("env/shop", "API_KEY");
        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            VaultUpgrade.Run(vault);
            vault.EditItem(own, new ItemEdit { Fields = [new FieldEdit("API_KEY", "API_KEY", Type: FieldType.Note)] });
            vault.AddEntry(new VaultEntry { GroupPath = "env/shop", Title = ".env", Username = "", Password = "", Notes = "" });
            vault.SetFields(UpgradeFixture.Home, [new FieldWrite("API_KEY", "one\ntwo", true)]);
            vault.AddTag(UpgradeFixture.Home, "env:shop");
            vault.Save();
        }

        // The home item the first upgrade retired is in the Trash under the same title.
        ForeignEdit.InFile(_path, UpgradeFixture.Password, database => database.RootGroup.GetEntries(true)
            .Single(entry => entry.Strings.ReadSafe("API_KEY") == "one\ntwo").CustomData.Set("keypaste.fields", """[{"name":"API_KEY","type":"multiline"}]"""));
        ForeignEdit.InFile(_path, UpgradeFixture.Password, database => database.RootGroup.GetEntries(true)
            .Single(entry => entry.Strings.ReadSafe("API_KEY") == "one\ntwo").CustomData.Set("keypaste.hidden-notes", """["API_KEY"]"""));

        using (var vault = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            VaultUpgrade.Run(vault);
            Assert.Equal(1, vault.TakeAllEnvDifferences());
            Assert.Equal("one\ntwo", vault.ReadField(own, "API_KEY"));
            Assert.Equal(["API_KEY"], Hidden(vault, own));
        }
    }

    /// <summary>An import converts in memory, and a note the person typed arrives readable though 1.0.2 masked it.</summary>
    [Fact]
    public void An_import_brings_a_typed_note_102_masked_in_readable()
    {
        var target = Path.Combine(_directory, "target.kdbx");
        using var vault = ClaimedVault.Create(target, "target-pw");
        using (var source = Import.KdbxImport.Open(UpgradeFixture.CopyNotes(_directory), UpgradeFixture.Password, null))
        {
            source.ApplyTo(vault, source.DefaultPlan(vault, "imported"));
        }

        var router = EntryName.Of(vault.ReadEntries().Single(entry => entry.Title == "Router"));
        Assert.All(vault.Fields(router)!, field => Assert.Equal(FieldType.Note, field.Type));
        Assert.Equal(["Steps"], Hidden(vault, router));
    }

    private static string[] Hidden(Vault vault, EntryName name) =>
        [.. vault.Fields(name)!.Where(field => FieldTypes.StartsHidden(field, vault.Find(name)!.Kind)).Select(field => field.Name).Order(StringComparer.Ordinal)];

    /// <summary>Importing a vault 1.0.2 wrote brings its items in as this keypaste keeps them; one a newer keypaste wrote is refused.</summary>
    [Fact]
    public void An_import_converts_what_it_brings_in_and_refuses_a_newer_file()
    {
        var target = Path.Combine(_directory, "target.kdbx");
        using (var vault = ClaimedVault.Create(target, "target-pw"))
        using (var source = Import.KdbxImport.Open(_path, UpgradeFixture.Password, null))
        {
            source.ApplyTo(vault, source.DefaultPlan(vault, "imported"));
            vault.Save();
        }

        Assert.DoesNotContain(ForeignEdit.Read(target, "target-pw", database => database.RootGroup.GetEntries(true).Select(entry => entry.CustomData.Get("keypaste.fields")).OfType<string>().ToList()), layout => layout.Contains("\"hidden\"", StringComparison.Ordinal));
        using (var vault = ClaimedVault.Open(target, "target-pw"))
        {
            Assert.Contains(vault.ReadEntries(), entry => entry.GroupPath.EndsWith("env/shop", StringComparison.Ordinal) && entry.Title == "api_url");
        }

        UpgradeFixture.WriteFormat(_path, "2");
        Assert.Throws<VaultFormatTooNewException>(() => Import.KdbxImport.Open(_path, UpgradeFixture.Password, null).Dispose());
    }

    /// <summary>The project's ID and the IDs 1.0.2's export gave API_KEY and api_url on the home item.</summary>
    private (string Id, string ApiKeyId, string ApiUrlId) ProjectIdsBefore()
    {
        using var vault = Vault.OpenReadOnly(_path, UpgradeFixture.Password);
        var record = ProjectRecords.Find(vault, "shop")!;
        var home = vault.Find(UpgradeFixture.Home)!.Uuid;
        return (record.Id, record.VariableId(home, "API_KEY")!, record.VariableId(home, "api_url")!);
    }
}
