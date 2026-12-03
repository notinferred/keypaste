using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>One edit of a whole item, its title, standard fields, custom fields and tags, written as one revision or not at all.</summary>
[Trait("Level", "Integration")]
public sealed class VaultItemEditTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _stripe = new("api", "Stripe");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-item-edit-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_whole_edit_is_one_revision_and_one_edit_naming_both_names()
    {
        using var vault = Seeded();
        var edits = new List<VaultEdit>();
        vault.Edited += (_, edit) => edits.Add(edit);
        var revisions = vault.ReadHistory(_stripe)!.Count;

        var result = vault.EditItem(_stripe, new ItemEdit
        {
            Title = "Stripe live",
            Username = "ops",
            Password = "new-password",
            Url = "https://dashboard.stripe.com",
            Notes = "rotated",
            Fields = [new FieldEdit("KEY", "SECRET_KEY", "sk-2"), new FieldEdit("Region", null), new FieldEdit(null, "Plan", "pro", Protect: false)],
            AddedTags = ["work"],
            RemovedTags = ["old"],
        });

        var renamed = new EntryName("api", "Stripe live");
        Assert.Equal(ItemEditOutcome.Edited, result.Outcome);
        Assert.Equal(renamed, result.Name);
        Assert.Null(vault.Find(_stripe));
        var entry = vault.Find(renamed)!;
        Assert.Equal(("ops", "new-password", "https://dashboard.stripe.com", "rotated"), (entry.Username, entry.Password, entry.Url, entry.Notes));
        Assert.Equal([new EntryField("Plan", false, false), new EntryField("SECRET_KEY", true, false)], vault.Fields(renamed));
        Assert.Equal("sk-2", vault.ReadField(renamed, "SECRET_KEY"));
        Assert.Equal(["work"], vault.Tags(renamed));

        var history = vault.ReadHistory(renamed)!;
        Assert.Equal(revisions + 1, history.Count);
        Assert.Equal("Stripe", history[0].Fields.Title);
        Assert.Contains(history[0].CustomFields, field => field.Name == "Region");
        Assert.Equal([_stripe, renamed], Assert.Single(edits).Entries);
    }

    [Fact]
    public void A_field_keeps_its_value_and_flag_unless_the_edit_names_them_and_two_fields_can_trade_names()
    {
        using var vault = Seeded();

        vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("KEY", "Region"), new FieldEdit("Region", "KEY", Protect: true)] });

        Assert.Equal([new EntryField("KEY", true, false), new EntryField("Region", true, false)], vault.Fields(_stripe));
        Assert.Equal("eu", vault.ReadField(_stripe, "KEY"));
        Assert.Equal("sk-1", vault.ReadField(_stripe, "Region"));
    }

    [Fact]
    public void An_edit_that_asks_for_what_the_item_holds_writes_nothing()
    {
        using var vault = Seeded();
        var revisions = vault.ReadHistory(_stripe)!.Count;

        var result = vault.EditItem(_stripe, new ItemEdit
        {
            Title = "Stripe",
            Username = "me",
            Fields = [new FieldEdit("KEY", "KEY", "sk-1", Protect: true)],
            AddedTags = ["old"],
            RemovedTags = ["absent"],
        });

        Assert.Equal(ItemEditOutcome.Unchanged, result.Outcome);
        Assert.Equal(revisions, vault.ReadHistory(_stripe)!.Count);
        Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));
    }

    [Theory]
    [InlineData("Neighbour", OrganizeOutcome.DestinationOccupied)]
    [InlineData("a/b", OrganizeOutcome.NameRefused)]
    public void A_refused_title_changes_nothing(string title, OrganizeOutcome refusal)
    {
        using var vault = Seeded();

        var result = vault.EditItem(_stripe, new ItemEdit { Title = title, Notes = "not written" });

        Assert.Equal(ItemEditOutcome.TitleRefused, result.Outcome);
        Assert.Equal(refusal, result.TitleRefusal);
        Assert.Equal(string.Empty, vault.Find(_stripe)!.Notes);
        Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));
    }

    public static TheoryData<FieldEdit> RefusedFields =>
    [
        new FieldEdit("Region", "key"),
        new FieldEdit(null, "KEY", "x"),
        new FieldEdit("ABSENT", "ABSENT", "x"),
        new FieldEdit("Region", "Password"),
        new FieldEdit("Region", "otp"),
        new FieldEdit(null, null),
    ];

    [Theory]
    [MemberData(nameof(RefusedFields))]
    public void A_refused_field_changes_nothing(FieldEdit field)
    {
        using var vault = Seeded();

        Assert.Throws<VaultException>(() => vault.EditItem(_stripe, new ItemEdit { Notes = "not written", Fields = [field] }));

        Assert.Equal(string.Empty, vault.Find(_stripe)!.Notes);
        Assert.Equal([new EntryField("KEY", true, false), new EntryField("Region", false, false)], vault.Fields(_stripe));
        Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));
    }

    [Fact]
    public void An_item_that_is_not_there_is_answered_as_such()
    {
        using var vault = Seeded();

        Assert.Equal(ItemEditOutcome.NothingMatched, vault.EditItem(new EntryName("api", "absent"), new ItemEdit { Notes = "x" }).Outcome);
    }

    [Fact]
    public void An_edit_is_never_shown_by_its_values()
    {
        var edit = new ItemEdit { Password = "the-password", Fields = [new FieldEdit("KEY", "KEY", "the-value")] };

        Assert.DoesNotContain("the-password", edit.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("the-value", edit.Fields[0].ToString(), StringComparison.Ordinal);
    }

    private Vault Seeded()
    {
        var vault = ClaimedVault.Create(Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".kdbx"), _master);
        vault.AddEntry(new VaultEntry { Title = _stripe.Title, GroupPath = _stripe.GroupPath, Username = "me", Password = "login-password" });
        vault.AddEntry(new VaultEntry { Title = "Neighbour", GroupPath = _stripe.GroupPath, Password = "other" });
        vault.SetFields(_stripe, [new FieldWrite("KEY", "sk-1"), new FieldWrite("Region", "eu", Protect: false)]);
        vault.AddTag(_stripe, "old");
        vault.Save();
        return vault;
    }
}
