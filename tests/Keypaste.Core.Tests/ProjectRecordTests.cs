using System.Text;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A project's record in <c>.keypaste/projects</c>: made the first time a reference needs its IDs, never at unlock; its IDs kept through
/// a rename in keypaste; and an entry no list, search or agent ever shows as an item.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectRecordTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-project-record-").FullName;

    public ProjectRecordTests()
    {
        using var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        ProjectVariables.Set(created, "acme-api", "DATABASE_URL", "dev-db-sentinel");
        ProjectVariables.Set(created, "acme-api", "staging", "DATABASE_URL", "staging-db-sentinel");
        ProjectVariables.Set(created, "acme-api", "staging", "STRIPE_KEY", "stripe-sentinel");
        created.Save();
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Ensure_makes_one_record_holding_the_projects_id_name_stages_and_each_variables_item_and_field()
    {
        string stagingItem;

        using (var vault = Open())
        {
            stagingItem = vault.EntryUuid(ProjectVariables.Home("acme-api", "staging"))!;
            var update = ProjectRecords.Ensure(vault, "acme-api");
            Assert.True(update.Changed);
            vault.Save();
        }

        using var reopened = Open();
        var record = Assert.Single(ProjectRecords.Read(reopened));
        Assert.Equal("acme-api", record.Name);
        Assert.True(ProjectIds.IsValid(record.Id));
        Assert.Equal(["dev", "staging"], record.Stages.Select(stage => stage.Name));
        Assert.Equal(3, record.Variables.Count);
        Assert.Contains(record.Variables, variable => variable.Field == "STRIPE_KEY" && variable.Item == stagingItem);

        var ids = record.Stages.Select(stage => stage.Id).Concat(record.Variables.Select(variable => variable.Id)).Prepend(record.Id).ToList();
        Assert.All(ids, id => Assert.Matches("^[a-z2-9]{8}$", id));
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());

        // An entry of keypaste's own, titled with the project, and never listed as an item.
        Assert.Equal("acme-api", Assert.Single(reopened.ReadRecords(ReservedGroups.Projects, "keypaste.project")).Title);
        Assert.DoesNotContain(reopened.ReadEntries(), entry => ReservedGroups.IsReserved(entry.GroupPath));
    }

    [Fact]
    public void No_record_is_made_at_unlock_and_an_unlock_saves_nothing()
    {
        ForeignEdit.InFile(VaultPath, EnvStoreTests.MasterPassword, database =>
            database.RootGroup.GetEntries(true).First(entry => entry.HasTag("env:acme-api")).AddTag("env:tagged-elsewhere"));
        var before = File.ReadAllBytes(VaultPath);

        using (var vault = Open())
        {
            Assert.DoesNotContain(ProjectRecords.Read(vault), record => record.Name == "tagged-elsewhere");
            Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));
        }

        Assert.Equal(before, File.ReadAllBytes(VaultPath));
    }

    [Fact]
    public void Ensure_again_changes_nothing_and_a_new_variable_gets_an_id_beside_the_kept_ones()
    {
        ProjectRecord first;

        using (var vault = Open())
        {
            first = ProjectRecords.Ensure(vault, "acme-api").Record!;
            vault.Save();
        }

        using (var vault = Open())
        {
            var again = ProjectRecords.Ensure(vault, "acme-api");
            Assert.False(again.Changed);
            Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));

            ProjectVariables.Set(vault, "acme-api", "staging", "NEW_KEY", "new-sentinel");
            var grown = ProjectRecords.Ensure(vault, "acme-api");
            Assert.True(grown.Changed);
            Assert.Equal(first.Id, grown.Record!.Id);
            Assert.Equal(first.Variables, grown.Record.Variables.Take(first.Variables.Count));
            Assert.Equal("NEW_KEY", grown.Record.Variables[^1].Field);
        }
    }

    [Fact]
    public void A_project_no_item_is_tagged_into_gets_no_record()
    {
        using var vault = Open();

        Assert.Equal(new ProjectRecordUpdate(null, false), ProjectRecords.Ensure(vault, "nothing-here"));
        Assert.DoesNotContain(ProjectRecords.Read(vault), record => record.Name == "nothing-here");
    }

    [Fact]
    public void Renaming_the_project_and_a_stage_in_keypaste_keeps_every_id()
    {
        ProjectRecord before;

        using (var vault = Open())
        {
            before = ProjectRecords.Ensure(vault, "acme-api").Record!;

            Assert.True(ProjectRename.Preview(vault, "acme-api", "acme-web").TryApply(vault, out var renamed), renamed);
            Assert.True(StageRename.Preview(vault, "acme-web", "staging", "qa").TryApply(vault, out var restaged), restaged);
            vault.Save();
        }

        using var reopened = Open();
        var after = Assert.Single(ProjectRecords.Read(reopened));
        Assert.Equal("acme-web", after.Name);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(before.Stages.Select(stage => stage.Id), after.Stages.Select(stage => stage.Id));
        Assert.Equal(["dev", "qa"], after.Stages.Select(stage => stage.Name));
        Assert.Equal(before.Variables, after.Variables);
        Assert.False(ProjectRecords.Ensure(reopened, "acme-web").Changed);
    }

    [Fact]
    public void Renaming_a_variables_field_in_keypaste_keeps_its_id_and_removing_it_drops_it()
    {
        var staging = ProjectVariables.Home("acme-api", "staging");
        ProjectRecord before;

        using (var vault = Open())
        {
            before = ProjectRecords.Ensure(vault, "acme-api").Record!;
            vault.EditItem(staging, new ItemEdit { Fields = [new FieldEdit("STRIPE_KEY", "STRIPE_SECRET")] });
            vault.Save();
        }

        var stripe = before.Variables.Single(variable => variable.Field == "STRIPE_KEY");

        using (var vault = Open())
        {
            var renamed = ProjectRecords.Find(vault, "acme-api")!;
            Assert.Equal(stripe with { Field = "STRIPE_SECRET" }, renamed.Variables.Single(variable => variable.Id == stripe.Id));
            Assert.False(ProjectRecords.Ensure(vault, "acme-api").Changed);

            Assert.True(vault.RemoveField(staging, "STRIPE_SECRET"));
            var removed = ProjectRecords.Find(vault, "acme-api")!;
            Assert.DoesNotContain(removed.Variables, variable => variable.Id == stripe.Id);
            Assert.Equal([stripe.Id], removed.Removed);
        }
    }

    [Fact]
    public void Hand_edited_record_fields_never_crash_and_an_id_claimed_twice_links_nothing()
    {
        string stripeId;

        using (var vault = Open())
        {
            stripeId = ProjectRecords.Ensure(vault, "acme-api").Record!.Variables.Single(variable => variable.Field == "STRIPE_KEY").Id;
            var staging = vault.EntryUuid(ProjectVariables.Home("acme-api", "staging"))!;
            vault.Save();

            ForeignEdit.InFile(VaultPath, EnvStoreTests.MasterPassword, database =>
            {
                var record = RecordEntry(database);
                Set(record, "keypaste.variables",
                    $$"""[{"id":"{{stripeId}}","item":"{{staging}}","field":"STRIPE_KEY"},{"id":"{{stripeId}}","item":"{{staging}}","field":"DATABASE_URL"},{"id":5,"item":true},"text",null,[],{"id":"BAD ID","item":"x","field":"y"}]""");
                Set(record, "keypaste.stages", "{not json");
                Set(record, "keypaste.removed", """{"a":1}""");
                Set(record, "keypaste.formerly", """[1,null,"acme-api",{}]""");
                Twin(record, twin => Set(twin, "keypaste.project", "NOT VALID!"));
                Twin(record, twin => Set(twin, "keypaste.name", string.Empty));
                Twin(record, twin => Set(twin, "keypaste.variables", "\u0000]["));
            });
        }

        using var reopened = Open();
        var records = ProjectRecords.Read(reopened);
        Assert.Equal(2, records.Count);

        // Stages nobody can read come back from the record's earlier versions and the items' links.
        Assert.Equal(["dev", "staging"], records.SelectMany(record => record.Stages).Select(stage => stage.Name).Distinct().Order(StringComparer.Ordinal));
        Assert.All(records, record => Assert.Empty(record.Removed));
        Assert.All(records, record => Assert.Empty(record.Formerly));
        Assert.Equal([0, 2], records.Select(record => record.Variables.Count).Order());
        _ = ProjectRecords.Findings(reopened);

        var resolved = EnvReferenceResolution.Resolve(reopened, Document($"STRIPE=kp://acme-api/staging/STRIPE_KEY?id={stripeId}\n"), TimeProvider.System);
        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Empty(resolved.Variables);
        Assert.Contains("more than one variable", Assert.Single(resolved.Problems).Reason, StringComparison.Ordinal);

        var byName = EnvReferenceResolution.Resolve(reopened, Document("STRIPE=kp://acme-api/staging/STRIPE_KEY\n"), TimeProvider.System);
        Assert.Equal("stripe-sentinel", Assert.Single(byName.Variables).Value);
    }

    [Fact]
    public void Two_records_of_one_project_are_one_the_oldest_primary_and_both_relinked_together_after_a_rename_elsewhere()
    {
        ProjectRecord primary;

        using (var vault = Open())
        {
            primary = ProjectRecords.Ensure(vault, "acme-api").Record!;
            var staging = vault.EntryUuid(ProjectVariables.Home("acme-api", "staging"))!;
            vault.Save();

            // Another copy made its own record of the project, later, before the two synced, and the field was renamed elsewhere.
            ForeignEdit.InFile(VaultPath, EnvStoreTests.MasterPassword, database =>
            {
                var record = RecordEntry(database);
                Twin(record, twin =>
                {
                    twin.CreationTime = record.CreationTime.AddHours(1);
                    Set(twin, "keypaste.project", "aliasprj");
                    Set(twin, "keypaste.stages", "[]");
                    Set(twin, "keypaste.variables", $$"""[{"id":"aliasvar","item":"{{staging}}","field":"STRIPE_KEY"}]""");
                });

                var item = database.RootGroup.GetEntries(true).Single(entry => entry.Uuid.ToHexString().Equals(staging, StringComparison.OrdinalIgnoreCase));
                var value = item.Strings.Get("STRIPE_KEY")!;
                item.Strings.Remove("STRIPE_KEY");
                item.Strings.Set("STRIPE_SECRET", value);
            });
        }

        using var reopened = Open();
        var records = ProjectRecords.Read(reopened);
        Assert.Equal(2, records.Count);
        Assert.Equal(primary.Id, ProjectRecords.Find(reopened, "acme-api")!.Id);
        Assert.Equal(primary.Id, ProjectRecords.FindById(reopened, "aliasprj")!.Id);
        Assert.Null(ProjectRecords.FindById(reopened, "nosuchid"));
        Assert.All(records, record => Assert.DoesNotContain(record.Variables, variable => variable.Field == "STRIPE_KEY"));
        Assert.Equal("STRIPE_SECRET", records[1].Variables.Single(variable => variable.Id == "aliasvar").Field);
        Assert.Empty(ProjectRecords.Findings(reopened));
        Assert.False(ProjectRecords.Ensure(reopened, "acme-api").Changed);

        var stripe = primary.Variables.Single(variable => variable.Field == "STRIPE_KEY").Id;

        foreach (var id in new[] { stripe, "aliasvar" })
        {
            var resolved = EnvReferenceResolution.Resolve(reopened, Document($"STRIPE=kp://acme-api/staging/STRIPE_KEY?id={id}\n"), TimeProvider.System);
            Assert.Equal("stripe-sentinel", Assert.Single(resolved.Variables).Value);
            Assert.Equal($"kp://acme-api/staging/STRIPE_SECRET?id={id}", Assert.Single(resolved.Warnings).Rewrite);
        }
    }

    [Fact]
    public void A_variable_a_merge_dropped_is_restored_from_the_records_history_at_unlock_without_a_save()
    {
        ProjectRecord before;

        using (var vault = Open())
        {
            before = ProjectRecords.Ensure(vault, "acme-api").Record!;
            var staging = vault.EntryUuid(ProjectVariables.Home("acme-api", "staging"))!;
            vault.Save();

            var kept = before.Variables.Where(variable => variable.Field != "STRIPE_KEY")
                .Select(variable => $$"""{"id":"{{variable.Id}}","item":"{{variable.Item}}","field":"{{variable.Field}}"}""");
            ForeignEdit.InFile(VaultPath, EnvStoreTests.MasterPassword, database =>
            {
                var record = RecordEntry(database);
                var all = record.Strings.ReadSafe("keypaste.variables");
                Set(record, "keypaste.variables", all.Insert(all.Length - 1, $$""",{"id":"ghostvar","item":"{{staging}}","field":"GONE_FIELD"}"""));
                record.CreateBackup(database);
                Set(record, "keypaste.variables", "[" + string.Join(",", kept) + "]");
            });
        }

        var bytes = File.ReadAllBytes(VaultPath);

        using (var reopened = Open())
        {
            var restored = ProjectRecords.Find(reopened, "acme-api")!;
            Assert.Equal(before.Variables.OrderBy(variable => variable.Id, StringComparer.Ordinal), restored.Variables.OrderBy(variable => variable.Id, StringComparer.Ordinal));
            Assert.DoesNotContain(restored.Variables, variable => variable.Id == "ghostvar");
        }

        Assert.Equal(bytes, File.ReadAllBytes(VaultPath));
    }

    [Fact]
    public void A_record_deleted_in_another_app_is_not_listed_in_trash_and_comes_back_under_its_id()
    {
        string id;

        using (var vault = Open())
        {
            id = ProjectRecords.Ensure(vault, "acme-api").Record!.Id;
            vault.Save();
        }

        ForeignEdit.InFile(VaultPath, EnvStoreTests.MasterPassword, database =>
        {
            var bin = new KeePassLib.PwGroup(true, true, "Recycle Bin", KeePassLib.PwIcon.TrashBin);
            database.RootGroup.AddGroup(bin, true);
            database.RecycleBinEnabled = true;
            database.RecycleBinUuid = bin.Uuid;
            var record = RecordEntry(database);
            record.ParentGroup.Entries.Remove(record);
            bin.AddEntry(record, true);
            var item = database.RootGroup.GetEntries(true).First(entry => entry.Strings.Exists("STRIPE_KEY"));
            item.ParentGroup.Entries.Remove(item);
            bin.AddEntry(item, true);
        });

        using var reopened = Open();
        Assert.Equal(id, Assert.Single(ProjectRecords.Read(reopened)).Id);
        Assert.Equal([ProjectVariables.Home("acme-api", "staging").Title], reopened.ReadRecycled().Select(recycled => recycled.Title));
    }

    [Fact]
    public void Each_record_is_marked_as_keypastes_hidden_from_browser_fill_with_nothing_for_password_reports()
    {
        using (var vault = Open())
        {
            ProjectRecords.Ensure(vault, "acme-api");
            vault.Save();
        }

        string? notes = null;
        string? hidden = null;
        string? password = null;
        bool checkedQuality = false;
        ForeignEdit.InFile(VaultPath, EnvStoreTests.MasterPassword, database =>
        {
            var record = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.Exists("keypaste.project"));
            notes = record.Strings.ReadSafe(KeePassLib.PwDefs.NotesField);
            hidden = record.CustomData.Get("BrowserHideEntry");
            checkedQuality = record.QualityCheck;
            password = record.Strings.ReadSafe(KeePassLib.PwDefs.PasswordField);
        });

        Assert.Contains("keypaste reads and writes it", notes, StringComparison.Ordinal);
        Assert.Equal("true", hidden);

        // It has no password for a report to read, and the mark would need KDBX 4.1.
        Assert.Equal(string.Empty, password);
        Assert.True(checkedQuality);
        Assert.Equal(0, File.ReadAllBytes(VaultPath)[8]);
    }

    /// <summary>Taking an item out of its project renames nothing, so it is no finding; its variables' IDs are refused for that reason and answer again once it is back.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_item_taken_out_of_its_project_is_no_finding_and_its_ids_answer_again_when_it_is_put_back(bool inAnotherProject)
    {
        using var vault = Open();
        var staging = ProjectVariables.Home("acme-api", "staging");

        if (inAnotherProject)
        {
            Assert.True(vault.AddTag(staging, "env:website"));
        }

        var stripe = ProjectRecords.Ensure(vault, "acme-api").Record!.Variables.Single(variable => variable.Field == "STRIPE_KEY").Id;
        var line = $"STRIPE=kp://acme-api/staging/STRIPE_KEY?id={stripe}\n";
        Assert.True(vault.RemoveTags(staging, ["env:acme-api:staging"]));
        vault.Save();

        Assert.Empty(ProjectRecords.Findings(vault));
        var refused = EnvReferenceResolution.Resolve(vault, Document(line), TimeProvider.System);
        Assert.Empty(refused.Variables);
        Assert.Contains("its ID names acme-api/STRIPE_KEY, whose item is no longer in acme-api", Assert.Single(refused.Problems).Reason, StringComparison.Ordinal);

        Assert.True(vault.AddTag(staging, "env:acme-api:staging"));
        vault.Save();

        Assert.Empty(ProjectRecords.Findings(vault));
        Assert.Equal("stripe-sentinel", Assert.Single(EnvReferenceResolution.Resolve(vault, Document(line), TimeProvider.System).Variables).Value);
    }

    /// <summary>Two items of one name each give their own variable its own ID.</summary>
    [Fact]
    public void Each_of_two_items_of_one_name_gives_its_variable_its_own_id()
    {
        using var vault = Open();
        var twin = ProjectVariables.AddTwin(vault, "acme-api", "staging", "TWIN_KEY", "twin-sentinel");
        var record = ProjectRecords.Ensure(vault, "acme-api").Record!;

        var ids = ProjectRecords.IdsOf(vault, "acme-api", EnvResolution.List(vault, "acme-api", "staging").Sources);

        Assert.Equal(["DATABASE_URL", "STRIPE_KEY", "TWIN_KEY"], ids.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(record.Variables.Single(variable => variable.Item == twin.Uuid).Id, ids["TWIN_KEY"]);
    }

    [Fact]
    public void An_export_writes_the_projects_sealed_header_and_no_stage_named_reference()
    {
        using var vault = Open();
        var made = ProjectSealKey.Ensure(vault, "acme-api");
        vault.Save();

        var export = EnvReferenceExport.Run(vault, "acme-api", "staging", targetPath: null, replace: false);

        Assert.Equal(EnvReferenceExportOutcome.Written, export.Outcome);
        Assert.StartsWith($"[acme-api id={made.Record!.Id}]\n# keypaste-seal: 1 {made.Key!.Id} ", export.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("kp://", export.Text, StringComparison.Ordinal);
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(export.Text), out var file, out _));
        Assert.Equal(EnvSealCheck.Verified, file!.TryVerify(vault, out _, out _));
    }

    [Fact]
    public void An_export_is_refused_while_the_project_has_no_seal_key()
    {
        using var vault = Open();

        var export = EnvReferenceExport.Run(vault, "acme-api", "staging", targetPath: null, replace: false);

        Assert.Equal(EnvReferenceExportOutcome.Refused, export.Outcome);
        Assert.Contains("no seal key", export.Problem, StringComparison.Ordinal);
    }

    private Vault Open() => ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);

    private static KeePassLib.PwEntry RecordEntry(KeePassLib.PwDatabase database) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.Exists("keypaste.project"));

    private static void Set(KeePassLib.PwEntry entry, string field, string value) =>
        entry.Strings.Set(field, new KeePassLib.Security.ProtectedString(false, value));

    /// <summary>A copy of a record under a new UUID beside it, as another copy of the vault would make, changed by <paramref name="change"/>.</summary>
    private static void Twin(KeePassLib.PwEntry record, Action<KeePassLib.PwEntry> change)
    {
        var twin = record.CloneDeep();
        twin.SetUuid(new KeePassLib.PwUuid(true), true);
        change(twin);
        record.ParentGroup.AddEntry(twin, true);
    }

    private static EnvReferenceDocument Document(string text)
    {
        Assert.True(EnvReferenceFile.TryParse(Encoding.UTF8.GetBytes(text), out var document));
        return document;
    }
}
