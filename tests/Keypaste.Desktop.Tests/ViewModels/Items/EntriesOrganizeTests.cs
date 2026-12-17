using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// Organizing and finding from the Entries screen, against a real KDBX.
/// </summary>
/// <remarks>
/// <para>
/// Two claims carry this file. <b>A write goes through and is in the file afterwards</b>, which is
/// checked by reopening rather than by reading the screen back; and <b>a refusal leaves the file
/// byte-identical</b>, which is checked by a digest taken before it.
/// </para>
/// <para>
/// The second has a sharper form that the digest alone does not reach:
/// <see cref="A_refused_organize_is_not_in_the_vault_the_next_save_writes"/> performs an unrelated
/// save afterwards, so a change left in the open vault by a refusal would be written out and caught.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class EntriesOrganizeTests : IDisposable
{
    internal const string Master = "correct horse battery staple";

    private readonly string _directory;
    private readonly string _vaultPath;

    public EntriesOrganizeTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-organize-screen-").FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using var vault = ClaimedVault.Create(_vaultPath, Master);

        vault.AddEntry(new VaultEntry
        {
            Title = "production",
            Username = "dba@example.test",
            Password = "first",
            Url = "https://db.example.test/admin",
            Notes = "recovery-code-in-the-notes",
            GroupPath = "servers",
        });

        // Replaced, so the entry has a history for an organize to carry.
        vault.UpdateEntry(new VaultEntry
        {
            Title = "production",
            Username = "dba@example.test",
            Password = "second",
            Url = "https://db.example.test/admin",
            Notes = "recovery-code-in-the-notes",
            GroupPath = "servers",
        });

        vault.AddEntry(new VaultEntry { Title = "staging", Password = "s", GroupPath = "servers" });
        vault.AddEntry(new VaultEntry { Title = "STRIPE_KEY", Password = "sk", GroupPath = "env/billing" });
        vault.AddEntry(new VaultEntry { Title = "github", Password = "gh" });
        vault.Save();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>A new title typed in place says nothing of agents while none sees the item by its title.</summary>
    [Fact]
    public void A_new_title_warns_only_when_an_agent_sees_the_item_by_title()
    {
        using var context = New();
        var entries = context.Entries;
        entries.Selected = entries.Rows.Single(row => row.Title == "github");

        entries.Detail!.EditPartCommand.Press(ItemParts.Title);
        entries.Detail.DraftTitle = "renamed";

        Assert.Null(entries.Detail.RenameAgentNote);
    }

    // ---------------------------------------------------------------- one entry, one write

    /// <summary>
    /// An item a KeePassXC group holds is in the flat list with every other, and a rename and an edit saved from the app
    /// leave it, and every group of the file, where they were.
    /// </summary>
    [Fact]
    public void An_item_in_a_KeePassXC_group_is_listed_flat_and_keeps_its_group_through_an_edit_and_a_save()
    {
        IReadOnlyList<string> groupsBefore;

        using (var before = ClaimedVault.Open(_vaultPath, Master))
        {
            groupsBefore = before.ReadGroupPaths();
        }

        using (var context = New())
        {
            var entries = context.Entries;

            Assert.Equal(
                ["STRIPE_KEY", "github", "production", "staging"],
                entries.Rows.Select(row => row.Title).Order(StringComparer.Ordinal));

            Select(entries, "servers", "production");
            Retitle(entries, "PROD_DB");

            Assert.Null(entries.Error);
            Assert.Equal(new EntryName("servers", "PROD_DB"), entries.Selected?.Name);

            var detail = entries.Detail!;
            detail.EditPartCommand.Press(ItemParts.Notes);
            detail.DraftNotes = "rotated";
            detail.KeepCommand.Press();

            Assert.False(detail.IsEditing, entries.Error);
        }

        using var reopened = ClaimedVault.Open(_vaultPath, Master);
        var name = new EntryName("servers", "PROD_DB");

        Assert.Equal(groupsBefore, reopened.ReadGroupPaths());
        Assert.Null(reopened.Find(new EntryName("servers", "production")));
        Assert.Equal(("second", "rotated"), (reopened.Find(name)!.Password, reopened.Find(name)!.Notes));
        Assert.Contains("first", reopened.ReadHistory(name)!.Select(revision => revision.Fields.Password));
    }

    /// <summary>
    /// A duplicate sits beside the item under a new title, with its values and no history, and is
    /// selected; it leaves out the project tags and says so, because a project takes one item for each
    /// variable.
    /// </summary>
    [Fact]
    public void A_duplicate_is_selected_beside_the_item_and_names_the_project_tags_it_left_out()
    {
        using (var vault = ClaimedVault.Open(_vaultPath, Master))
        {
            var key = new EntryName("env/billing", "STRIPE_KEY");
            Assert.True(vault.AddTag(key, "env:billing"));
            Assert.True(vault.AddTag(key, "finance"));
            vault.Save();
        }

        using (var context = New())
        {
            var entries = context.Entries;

            Select(entries, "env/billing", "STRIPE_KEY");
            entries.DuplicateCommand.Press();

            Assert.Null(entries.Error);
            Assert.Equal(new EntryName("env/billing", "STRIPE_KEY (copy)"), entries.Selected?.Name);
            Assert.Equal(
                "Duplicated STRIPE_KEY as STRIPE_KEY (copy). The copy leaves out the project tag env:billing, because a project takes one item for each variable. Tag the copy to put it in another project.",
                entries.Notice);

            Select(entries, "servers", "production");
            entries.DuplicateCommand.Press();

            Assert.Equal("Duplicated production as production (copy).", entries.Notice);
        }

        using var reopened = ClaimedVault.Open(_vaultPath, Master);
        var copy = new EntryName("env/billing", "STRIPE_KEY (copy)");

        Assert.Equal("sk", reopened.Find(copy)!.Password, StringComparer.Ordinal);
        Assert.Equal(["finance"], reopened.Tags(copy)!);
        Assert.Equal("second", reopened.Find(new EntryName("servers", "production (copy)"))!.Password, StringComparer.Ordinal);
        Assert.Empty(reopened.ReadHistory(new EntryName("servers", "production (copy)"))!);
    }

    // ---------------------------------------------------------------- refusals

    [Theory]
    [InlineData("staging")]
    [InlineData("a/b")]
    public void A_refused_organize_leaves_the_bytes_unchanged(string title)
    {
        var before = Digest(_vaultPath);

        using var context = New();
        var entries = context.Entries;

        Select(entries, "servers", "production");
        Retitle(entries, title);

        Assert.NotNull(entries.Error ?? entries.Detail!.TitleProblem);
        Assert.Equal(before, Digest(_vaultPath));
    }

    /// <summary>Saving the title an item already has is an edit that changes nothing: it closes and writes nothing.</summary>
    [Fact]
    public void Saving_the_same_title_writes_nothing()
    {
        var before = Digest(_vaultPath);

        using var context = New();
        var entries = context.Entries;

        Select(entries, "servers", "production");
        Retitle(entries, "production");

        Assert.Null(entries.Error);
        Assert.False(entries.Detail!.IsEditing);
        Assert.Equal(before, Digest(_vaultPath));
    }

    [Fact]
    public void A_cancelled_organize_leaves_the_bytes_unchanged()
    {
        var before = Digest(_vaultPath);

        using var context = New();
        var entries = context.Entries;

        Select(entries, "servers", "production");
        entries.Detail!.EditPartCommand.Press(ItemParts.Title);
        entries.Detail.DraftTitle = "something-else";
        entries.Detail.RestoreCommand.Press();

        Assert.False(entries.Detail.IsEditing);
        Assert.Equal(before, Digest(_vaultPath));
    }

    /// <summary>
    /// A refused rename leaves nothing in the open vault for the next save to write out, so this performs one: an
    /// ordinary add, through the screen, after the refusal.
    /// </summary>
    [Fact]
    public void A_refused_organize_is_not_in_the_vault_the_next_save_writes()
    {
        using (var context = New())
        {
            var entries = context.Entries;

            Select(entries, "servers", "production");
            // The title is taken beside it, which is what refuses.
            Retitle(entries, "staging");

            Assert.NotNull(entries.Error);

            // The refused title stays in its editor with the problem under it, and Esc puts back what the item holds.
            Assert.NotNull(entries.Detail!.EditProblem);
            entries.Detail.RestoreCommand.Press();
            Assert.False(entries.Detail.IsEditingPart);

            var form = NewItemForm.Open(entries, "unrelated");
            entries.ConfirmAddCommand.Press();

            Assert.Null(entries.Error);
        }

        using var reopened = ClaimedVault.Open(_vaultPath, Master);

        // The save happened, so the sweep below is not a sweep of a file nothing wrote.
        Assert.NotNull(reopened.Find(new EntryName(string.Empty, "unrelated")));

        Assert.Equal("second", reopened.Find(new EntryName("servers", "production"))!.Password, StringComparer.Ordinal);
        Assert.Equal("s", reopened.Find(new EntryName("servers", "staging"))!.Password, StringComparer.Ordinal);
    }

    // ---------------------------------------------------------------- finding

    [Fact]
    public void Search_does_not_find_an_entry_by_its_password()
    {
        using var context = New();
        var entries = context.Entries;

        // The positive control: the entry holding it is findable by something else.
        entries.Search = "production";
        Assert.NotEmpty(entries.Rows);

        entries.Search = "second";
        Assert.Empty(entries.Rows);
    }

    /// <summary>
    /// A title or a group match shows its own evidence, so only fields the row does not draw are named.
    /// </summary>
    [Fact]
    public void A_row_matched_on_a_visible_field_says_nothing_extra()
    {
        using var context = New();
        var entries = context.Entries;

        entries.Search = "production";

        var row = Assert.Single(entries.Rows);
        Assert.Empty(row.Why);
    }

    [Fact]
    public void A_row_matched_on_its_username_shows_the_username_and_names_no_field()
    {
        using var context = New();
        var entries = context.Entries;

        entries.Search = "example";

        var row = Assert.Single(entries.Rows);
        Assert.Empty(row.Why);
        Assert.Equal("dba@example.test", row.SecondLine);
    }

    [Fact]
    public void A_row_matched_on_its_website_alone_names_the_website()
    {
        using var context = New();
        var entries = context.Entries;

        entries.Search = "admin";

        var row = Assert.Single(entries.Rows);
        Assert.Equal("Website", row.Why);
    }

    /// <summary>A tag the query was in labels the row with that tag, which is a label and not a value.</summary>
    [Fact]
    public void A_row_matched_on_a_tag_names_the_tag()
    {
        using (var vault = ClaimedVault.Open(_vaultPath, Master))
        {
            Assert.True(vault.AddTag(new EntryName(string.Empty, "github"), "billing-ops"));
            vault.Save();
        }

        using var context = New();
        var entries = context.Entries;

        entries.Search = "OPS";

        var row = Assert.Single(entries.Rows);
        Assert.Equal("github", row.Title);
        Assert.Equal("tag billing-ops", row.Why);
    }

    [Fact]
    public void Clearing_the_query_lists_everything_again()
    {
        using var context = New();
        var entries = context.Entries;

        entries.Search = "dba@example.test";
        Assert.Single(entries.Rows);

        entries.Search = string.Empty;
        Assert.Equal(4, entries.Rows.Count);
        Assert.All(entries.Rows, row => Assert.Empty(row.Why));
    }

    // ---------------------------------------------------------------- what the selection survives

    [Fact]
    public void A_search_that_hides_the_selected_row_opens_its_first_match_and_one_with_none_closes_the_pane()
    {
        using var context = New();
        var entries = context.Entries;

        Select(entries, "servers", "production");
        Assert.NotNull(entries.Detail);

        entries.Search = "STRIPE";

        Assert.DoesNotContain(entries.Rows, row => row.Title == "production");
        Assert.NotEmpty(entries.Rows);
        Assert.Same(entries.Rows[0], entries.Selected);
        Assert.Equal(entries.Rows[0].Title, entries.Detail?.Title);

        entries.Search = "nothing-is-called-this";

        Assert.Null(entries.Detail);
    }

    /// <summary>
    /// A rename can take the entry out of the result that found it, and it stays where it is being
    /// looked at until a different question is asked.
    /// </summary>
    [Fact]
    public void A_renamed_entry_stays_listed_until_the_query_changes()
    {
        using var context = New();
        var entries = context.Entries;

        entries.Search = "production";
        Select(entries, "servers", "production");

        Retitle(entries, "renamed-away");

        Assert.Null(entries.Error);
        Assert.Contains(entries.Rows, row => row.Title == "renamed-away");
        Assert.Equal(new EntryName("servers", "renamed-away"), entries.Selected?.Name);

        // A different question, and the entry that no longer answers it goes.
        entries.Search = "staging";
        Assert.DoesNotContain(entries.Rows, row => row.Title == "renamed-away");
    }

    // ---------------------------------------------------------------- the lock

    [Fact]
    public void Locking_clears_the_query_the_results_and_the_selection()
    {
        using var context = New();
        var entries = context.Entries;

        entries.Search = "dba@example.test";
        Select(entries, "servers", "production");
        entries.Detail!.EditPartCommand.Press(ItemParts.Title);

        Assert.True(entries.Detail.IsEditing);

        context.Session.Lock(VaultLockReason.Manual);
        entries.Reload();

        Assert.Empty(entries.Search);
        Assert.Empty(entries.Rows);
        Assert.Null(entries.Selected);
        Assert.Null(entries.Detail);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Gives the open item another title by editing it in place and keeping it, as a person does.</summary>
    private static void Retitle(EntriesViewModel entries, string title)
    {
        var detail = entries.Detail!;
        detail.EditPartCommand.Press(ItemParts.Title);
        detail.DraftTitle = title;
        detail.KeepCommand.Press();
    }

    private static void Select(EntriesViewModel entries, string groupPath, string title) =>
        entries.Selected = entries.Rows.Single(row => row.Name == new EntryName(groupPath, title));

    private static string Digest(string path) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

    private UnlockedScreens New() => new(_vaultPath, Master);
}
