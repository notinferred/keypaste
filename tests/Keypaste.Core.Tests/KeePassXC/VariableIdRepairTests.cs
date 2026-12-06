using System.Text;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>
/// A field or project tag renamed in another app is matched back to its record when the vault opens, without a save of its own;
/// anything unclear is left and listed, never guessed.
/// </summary>
[Trait("Level", "Process")]
public sealed class VariableIdRepairTests
{
    private const string _project = "demo";
    private static readonly EntryName _stripe = new("services", "Stripe");

    /// <summary>KeePassXC's CLI cannot rename a field, so the rename goes through its XML export and import, which keep the item's UUID (S-0001a).</summary>
    [Fact]
    public void A_field_renamed_in_KeePassXC_is_relinked_at_unlock_keeping_its_id_and_its_reference_resolves()
    {
        using var file = Seeded(out var before);
        var stripe = before.Variables.Single(variable => variable.Field == "STRIPE_KEY");

        var export = file.Current();
        KeePassXcVault.Entry(export, _stripe.Title).Elements("String").Single(field => (string?)field.Element("Key") == "STRIPE_KEY").Element("Key")!.Value = "STRIPE_SECRET";
        var xml = Path.Combine(file.Directory_, "renamed.xml");
        export.Save(xml);
        var renamed = Path.Combine(file.Directory_, "renamed.kdbx");
        var (exit, _, error) = KeePassXcCli.Try($"{KeePassXcCli.Password}\n{KeePassXcCli.Password}", ["import", "-q", "-p", xml, renamed]);
        Assert.True(exit == 0, $"keepassxc-cli import exited {exit}: {error}");
        var bytes = File.ReadAllBytes(renamed);

        using (var vault = ClaimedVault.Open(renamed, KeePassXcCli.Password))
        {
            var record = ProjectRecords.Find(vault, _project)!;
            Assert.Equal(stripe with { Field = "STRIPE_SECRET" }, record.Variables.Single(variable => variable.Id == stripe.Id));
            Assert.Empty(ProjectRecords.Findings(vault));

            var document = Document($"STRIPE=kp://{_project}/dev/STRIPE_KEY?id={stripe.Id}\n");
            var resolved = EnvReferenceResolution.Resolve(vault, document, TimeProvider.System);
            Assert.Equal("stripe-value", Assert.Single(resolved.Variables).Value);
            Assert.Equal($"kp://{_project}/dev/STRIPE_SECRET?id={stripe.Id}", Assert.Single(resolved.Warnings).Rewrite);
        }

        // Matched in memory: the unlock wrote nothing, and the next save carries it.
        Assert.Equal(bytes, File.ReadAllBytes(renamed));
    }

    [Fact]
    public void Two_fields_of_one_item_renamed_at_once_are_left_and_listed_with_what_they_may_have_become()
    {
        using var file = Seeded(out var before);
        ForeignEdit.InFile(file.Path_, KeePassXcCli.Password, database =>
        {
            var item = Item(database);
            Rename(item, "STRIPE_KEY", "STRIPE_ONE");
            Rename(item, "STRIPE_WEBHOOK", "STRIPE_TWO");
        });

        using var vault = file.Open();
        Assert.Equal(before.Variables, ProjectRecords.Find(vault, _project)!.Variables);
        var findings = ProjectRecords.Findings(vault);
        Assert.Equal(["STRIPE_KEY", "STRIPE_WEBHOOK"], findings.Select(finding => finding.Name).Order(StringComparer.Ordinal));
        Assert.All(findings, finding =>
        {
            Assert.Equal(ProjectRecordFindingKind.VariableUnmatched, finding.Kind);
            Assert.Equal(["STRIPE_ONE", "STRIPE_TWO"], finding.Candidates.Order(StringComparer.Ordinal));
            Assert.Contains("may now be", finding.Text, StringComparison.Ordinal);
        });

        // A reference by the ID is refused with the finding, and one by the name is told it.
        var id = before.Variables.Single(variable => variable.Field == "STRIPE_KEY").Id;
        var refused = EnvReferenceResolution.Resolve(vault, Document($"STRIPE=kp://{_project}/dev/STRIPE_KEY?id={id}\n"), TimeProvider.System);
        Assert.Equal(EnvOutcome.Unusable, refused.Outcome);
        Assert.Empty(refused.Variables);
        Assert.Contains("may now be", Assert.Single(refused.Problems).Reason, StringComparison.Ordinal);

        var byName = EnvReferenceResolution.Resolve(vault, Document($"STRIPE=kp://{_project}/dev/STRIPE_KEY\n"), TimeProvider.System);
        Assert.Equal(EnvOutcome.Unusable, byName.Outcome);
        Assert.Contains("may now be", Assert.Single(byName.Warnings).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_project_tag_renamed_elsewhere_is_matched_by_its_variables_items_and_keeps_its_id()
    {
        using var file = Seeded(out var before);
        ForeignEdit.InFile(file.Path_, KeePassXcCli.Password, database =>
        {
            var item = Item(database);
            item.Tags.Remove($"env:{_project}");
            item.Tags.Add("env:demo-two");
        });

        using var vault = file.Open();
        Assert.Null(ProjectRecords.Find(vault, _project));
        var record = ProjectRecords.Find(vault, "demo-two")!;
        Assert.Equal(before.Id, record.Id);
        Assert.Equal(before.Variables, record.Variables);
        Assert.Empty(ProjectRecords.Findings(vault));
    }

    [Fact]
    public void A_project_tag_split_into_two_projects_elsewhere_is_left_and_listed()
    {
        using var file = Seeded(out _);
        ForeignEdit.InFile(file.Path_, KeePassXcCli.Password, database =>
        {
            var item = Item(database);
            item.Tags.Remove($"env:{_project}");
            item.Tags.Add("env:one");
            item.Tags.Add("env:two");
        });

        using var vault = file.Open();
        Assert.NotNull(ProjectRecords.Find(vault, _project));
        var finding = Assert.Single(ProjectRecords.Findings(vault));
        Assert.Equal(ProjectRecordFindingKind.ProjectUnmatched, finding.Kind);
        Assert.Equal(["one", "two"], finding.Candidates);
    }

    /// <summary>A vault keypaste made with one item in the project holding two typed variables, and the project's record, saved.</summary>
    private static KeePassXcVault Seeded(out ProjectRecord record)
    {
        var file = new KeePassXcVault();
        using var vault = file.Create();
        Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, _stripe.GroupPath, out _));
        vault.CreateEntry(
            new VaultEntry { GroupPath = _stripe.GroupPath, Title = _stripe.Title, Password = "login" },
            [new FieldWrite("STRIPE_KEY", "stripe-value", Type: FieldType.Hidden), new FieldWrite("STRIPE_WEBHOOK", "webhook-value", Type: FieldType.Hidden)],
            [$"env:{_project}"]);
        record = ProjectRecords.Ensure(vault, _project).Record!;
        vault.Save();
        return file;
    }

    private static PwEntry Item(PwDatabase database) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == _stripe.Title);

    private static void Rename(PwEntry item, string from, string to)
    {
        var value = item.Strings.Get(from)!;
        item.Strings.Remove(from);
        item.Strings.Set(to, new ProtectedString(value.IsProtected, value.ReadString()));
    }

    private static EnvReferenceDocument Document(string text)
    {
        Assert.True(EnvReferenceFile.TryParse(Encoding.UTF8.GetBytes(text), out var document));
        return document;
    }
}
