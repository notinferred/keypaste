using System.Globalization;
using System.Reflection;
using System.Text;
using KeePassLib;
using KeePassLib.Security;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What the app's search finds beyond names: an item by its fields' and attachments' names and by the values its page shows unmasked, never by one
/// that starts hidden, since that a query found it would confirm it. The terminal's and agents' searches find none of it.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ShownSearchTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _router = new("Home", "Router");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-shown-search-").FullName;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("Region", MatchedFields.FieldName, "Region")]
    [InlineData("eu-west", MatchedFields.FieldValue, "Region")]
    [InlineData("status.example", MatchedFields.FieldValue, "Status page")]
    [InlineData("support@", MatchedFields.FieldValue, "Support")]
    [InlineData("2031-05", MatchedFields.FieldValue, "Warranty ends")]
    [InlineData(null, MatchedFields.FieldValue, "Warranty ends")]
    [InlineData("yes", MatchedFields.FieldValue, "Rented")]
    [InlineData("Recovery codes", MatchedFields.FieldName, "Recovery codes")]
    [InlineData("lease.pdf", MatchedFields.Attachment, "lease.pdf")]
    public void An_item_is_found_by_what_its_page_shows_and_says_which_field_it_was(string? query, MatchedFields field, string label)
    {
        using var vault = Seeded();

        // No query stands for the date as the page draws it, in this computer's month names. A phrase in quotes is one word.
        query ??= new DateOnly(2031, 5, 17).ToString(FieldTypes.ShownDateFormat, CultureInfo.CurrentCulture);
        var match = Assert.Single(vault.SearchShown($"\"{query}\""));

        Assert.Equal(_router with { Uuid = null }, match.Name with { Uuid = null });
        Assert.Equal(field, match.Fields);
        var mark = Assert.Single(match.Marks);
        Assert.Equal(label, mark.Label);
        Assert.Equal(field != MatchedFields.FieldValue, mark.Spans.Count > 0);
    }

    [Theory]
    [InlineData("SENTINEL-password")]
    [InlineData("SENTINEL-secret")]
    [InlineData("SENTINEL-protected-text")]
    [InlineData("SENTINEL-untyped")]
    [InlineData("{REF:P@I:")]
    [InlineData("SENTINEL-file")]
    [InlineData("SENTINEL-issuer")]
    [InlineData("JBSWY3DPEHPK3PXP")]
    [InlineData("SENTINEL-content")]
    [InlineData("KPEX_PASSKEY")]
    [InlineData("SENTINEL-passkey")]
    [InlineData("SENTINEL-history")]
    [InlineData("SENTINEL-reserved")]
    [InlineData("SENTINEL-deleted")]
    public void An_item_is_never_found_by_what_its_page_hides(string hidden)
    {
        using var vault = Seeded();
        Assert.Single(vault.SearchShown("eu-west"));

        // Not whole, not begun, and not beside a word that does find the item.
        Assert.Empty(vault.SearchShown(hidden));
        Assert.Empty(vault.SearchShown(hidden[..^1]));
        Assert.Empty(vault.SearchShown("Router " + hidden));
        Assert.Empty(SavedSearchFinds(vault, hidden));
    }

    /// <summary>A note nobody hid is found by its lines, the item's own, a custom one, which keypaste protects in the file, and a kind's own text of several lines.</summary>
    [Fact]
    public void Notes_and_text_of_several_lines_are_found_while_nobody_hid_them()
    {
        using var vault = Seeded();
        vault.AddEntry(new VaultEntry { Title = "Me", GroupPath = "Home" });
        var me = new EntryName("Home", "Me");
        Assert.True(vault.SetKind(me, ItemKind.Identity));
        Assert.True(vault.SetFields(me, [new FieldWrite(KindFieldNames.Address, "SENTINEL-address", Protect: false, FieldType.Text)]));

        Assert.True(vault.SetFields(_router, [new FieldWrite("Kept", "SENTINEL-kept", Type: FieldType.Note)]));

        foreach (var shown in new[] { "SENTINEL-notes", "SENTINEL-memo", "SENTINEL-kept", "SENTINEL-address" })
        {
            Assert.Single(vault.SearchShown(shown));
            Assert.Single(SavedSearchFinds(vault, shown));
        }
    }

    /// <summary>A note is found until it is hidden and again once it is shown, though the search keeps what it judged between keystrokes.</summary>
    [Theory]
    [InlineData("Notes", "SENTINEL-notes")]
    [InlineData("Memo", "SENTINEL-memo")]
    [InlineData("Kept", "SENTINEL-kept")]
    public void A_note_marked_hidden_is_never_found(string note, string line)
    {
        using (var vault = Seeded())
        {
            Assert.True(vault.SetFields(_router, [new FieldWrite("Kept", "SENTINEL-kept", Type: FieldType.Note)]));
            Assert.Single(vault.SearchShown(line));
            Assert.True(vault.SetNoteHidden(_router, note, hidden: true));
            AssertNeverFound(vault, line);
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(VaultPath, _master);
        AssertNeverFound(reopened, line);
        Assert.True(reopened.SetNoteHidden(_router, note, hidden: false));
        Assert.Single(reopened.SearchShown(line));
    }

    /// <summary>Several lines another program put in a field with no type kept, or in a Text field, are only guessed to be a Note: hidden and never found until the person picks Note.</summary>
    [Theory]
    [InlineData("Recovery notes", "SENTINEL-lines\n8431-2207")]
    [InlineData("Config", "SENTINEL-lines\npassword=hunter2")]
    [InlineData("Backup", "SENTINEL-lines\nghp_16C7e42F292c6912E7710c838347")]
    [InlineData("Region", "SENTINEL-lines\nsecond line")]
    public void Lines_another_program_put_in_a_field_are_hidden_and_never_found_until_the_person_picks_Note(string name, string value)
    {
        using (var vault = Seeded())
        {
        }

        ForeignEdit.Apply(VaultPath, _master, _router.Title, new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc), entry => entry.Strings.Set(name, new ProtectedString(false, value)));

        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Upgrades.VaultUpgrade.Run(reopened);
        var guessed = reopened.Fields(_router)!.Single(field => field.Name == name);
        Assert.Equal((FieldType.Note, true, false), (guessed.Type!.Value, guessed.IsTypeGuessed, guessed.IsMarkedHidden));
        Assert.True(FieldDisplay.StartsHidden(guessed, ItemKind.Login));
        AssertNeverFound(reopened, "SENTINEL-lines");

        Assert.Equal(ItemEditOutcome.Edited, reopened.EditItem(_router, new ItemEdit { Fields = [new FieldEdit(name, name, Type: FieldType.Note)] }).Outcome);

        Assert.False(FieldDisplay.StartsHidden(reopened.Fields(_router)!.Single(field => field.Name == name), ItemKind.Login));
        Assert.Single(reopened.SearchShown("SENTINEL-lines"));
    }

    /// <summary>A guessed Note whose name holds no secret is shown and found, unless the file protects it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Lines_in_a_field_known_to_hold_no_secret_are_shown_and_found_unless_the_file_protects_them(bool isProtected)
    {
        using (var vault = Seeded())
        {
        }

        ForeignEdit.Apply(VaultPath, _master, _router.Title, new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc), entry => entry.Strings.Set("Address", new ProtectedString(isProtected, "SENTINEL-lines\nsecond line")));

        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Upgrades.VaultUpgrade.Run(reopened);
        var guessed = reopened.Fields(_router)!.Single(field => field.Name == "Address");
        Assert.True(guessed.IsTypeGuessed);
        Assert.Equal(isProtected, FieldDisplay.StartsHidden(guessed, ItemKind.Login));

        if (isProtected)
        {
            AssertNeverFound(reopened, "SENTINEL-lines");
        }
        else
        {
            Assert.Equal(FieldType.Note, guessed.Type);
            Assert.Single(reopened.SearchShown("SENTINEL-lines"));
        }
    }

    private static void AssertNeverFound(Vault vault, string line)
    {
        foreach (var query in new[] { line, line[..^1], "router " + line })
        {
            Assert.Empty(vault.SearchShown(query));
            Assert.Empty(SavedSearchFinds(vault, query));
        }
    }

    /// <summary>A protected field with no type kept and one whose type this version doesn't know are never found; the item's own notes are, though the file protects them.</summary>
    [Fact]
    public void A_protected_field_not_known_to_be_a_note_is_never_found_and_protected_notes_are()
    {
        using (var vault = Seeded())
        {
            Assert.True(vault.SetFields(_router, [new FieldWrite("Kept", "SENTINEL-kept", Type: FieldType.Note)]));
            vault.Save();
        }

        ForeignEdit.Apply(VaultPath, _master, _router.Title, new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc), entry =>
        {
            entry.Strings.Set("Elsewhere", new ProtectedString(true, "SENTINEL-elsewhere"));
            var layout = Assert.Single(entry.CustomData, held => held.Value.Contains("\"Kept\"", StringComparison.Ordinal));
            var later = layout.Value.Replace("\"note\"", "\"later-note\"", StringComparison.Ordinal);
            Assert.NotEqual(layout.Value, later);
            entry.CustomData.Set(layout.Key, later);
        });
        ForeignEdit.ProtectNotes(VaultPath, _master);

        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Assert.Single(reopened.SearchShown("Kept"));
        Assert.Contains(PwDefs.NotesField, ProtectedIn(reopened).Keys);

        Assert.Single(reopened.SearchShown("SENTINEL-notes"));

        foreach (var hidden in new[] { "SENTINEL-kept", "SENTINEL-elsewhere" })
        {
            AssertNeverFound(reopened, hidden);
        }
    }

    /// <summary>KeePassLib keeps the plaintext of a protected string once it is read as text, for as long as the vault is open.</summary>
    [Fact]
    public void A_search_leaves_no_protected_value_readable_in_memory()
    {
        using (var vault = Seeded())
        {
        }

        // Another app put a protected secret where keypaste kept a reference, which has to be read to tell that it is one no longer.
        ForeignEdit.Apply(VaultPath, _master, _router.Title, new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc), entry =>
            entry.Strings.Set("Linked", new ProtectedString(true, "SENTINEL-put-by-another-app")));

        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Assert.Single(reopened.SearchShown("eu-west"));
        Assert.Empty(reopened.SearchShown("SENTINEL-put"));

        var held = ProtectedIn(reopened);
        Assert.Contains("Linked", held.Keys);
        Assert.All(held, field => Assert.Null(Private(field.Value, "m_strPlainText")));
    }

    private static Dictionary<string, ProtectedString> ProtectedIn(Vault vault)
    {
        var database = Assert.IsType<PwDatabase>(Private(Private(vault, "_interop")!, "_database"));
        var entry = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == _router.Title);
        return entry.Strings.Where(field => field.Value.IsProtected).ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);
    }

    private static object? Private(object holder, string field)
    {
        var found = holder.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(found);
        return found.GetValue(holder);
    }

    /// <summary>A plain type holds only for the value keypaste typed: another app may since have put a secret there, so the page masks it and search drops it.</summary>
    [Fact]
    public void A_shown_value_another_app_replaced_is_no_longer_found()
    {
        using (var vault = Seeded())
        {
            Assert.Single(vault.SearchShown("eu-west"));
        }

        ForeignEdit.Apply(VaultPath, _master, "Router", new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc), entry =>
            entry.Strings.Set("Region", new ProtectedString(false, "SENTINEL-put-by-another-app")));

        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Assert.Empty(reopened.SearchShown("SENTINEL-put"));
        Assert.Single(reopened.SearchShown("Region"));
    }

    [Fact]
    public void An_item_names_already_found_keeps_its_score_and_reason_and_one_found_inside_scores_below_every_name()
    {
        using var vault = Seeded();
        vault.AddEntry(new VaultEntry { Title = "Region" });
        vault.AddEntry(new VaultEntry { Title = "Path", Url = "https://example.test/x-region" });

        foreach (var query in new[] { "region", "router", "home router", "r", "e", string.Empty })
        {
            var names = vault.Search(query);
            var shown = vault.SearchShown(query);

            foreach (var match in names)
            {
                var same = Assert.Single(shown, found => found.Uuid == match.Uuid);
                Assert.Equal((match.Score, match.Fields), (same.Score, same.Fields));
            }

            var inside = shown.ExceptBy(names.Select(match => match.Uuid), match => match.Uuid).ToList();
            Assert.All(inside, found => Assert.All(names, match => Assert.True(match.Score > found.Score, $"{query}: {found.Name.Title} ranks with {match.Name.Title}")));
        }

        Assert.Equal(["Region", "Path", "Router"], vault.SearchShown("region").OrderByDescending(match => match.Score).Select(match => match.Name.Title));
    }

    [Fact]
    public void Words_may_be_found_some_in_names_and_some_inside_and_a_term_keeps_to_its_own_kind()
    {
        using var vault = Seeded();

        var match = Assert.Single(vault.SearchShown("router eu-west"));
        Assert.Equal(MatchedFields.Title | MatchedFields.FieldValue, match.Fields);
        Assert.Empty(vault.SearchShown("title:eu-west"));
        Assert.Empty(vault.SearchShown("router tag:other eu-west"));
    }

    [Fact]
    public void A_saved_search_finds_what_the_search_finds()
    {
        using var vault = Seeded();

        foreach (var query in new[] { "Region", "eu-west", "lease.pdf", "router eu-west", "nothing-holds-this" })
        {
            Assert.Equal(vault.SearchShown(query).Select(match => match.Uuid), SavedSearchFinds(vault, query));
        }
    }

    /// <summary>The terminal's <c>ls</c> asks <see cref="Vault.Search"/> and an agent's <c>find_access</c> the index, and neither finds more than it did.</summary>
    [Theory]
    [InlineData("Region")]
    [InlineData("eu-west")]
    [InlineData("status.example")]
    [InlineData("support@")]
    [InlineData("2031-05")]
    [InlineData("lease.pdf")]
    [InlineData("SENTINEL-notes")]
    [InlineData("SENTINEL-memo")]
    public void The_terminal_and_agents_find_no_value_and_no_attachment(string query)
    {
        using var vault = Seeded();

        Assert.Empty(vault.Search(query));

        Assert.Equal(SavedRead.Current, vault.ReadSavedIndex((_, _) => true, out var index));
        var agent = AccessIndex.Find(index!, new AccessQuery { Text = query }).Found;

        // An agent sees which fields it may ask for, so a field's name finds the item for it, as before.
        Assert.Equal(query == "Region" ? 1 : 0, agent.Count);
    }

    private static IEnumerable<string> SavedSearchFinds(Vault vault, string query)
    {
        var group = SmartGroups.New("saved", [new SmartCondition(SmartRule.SearchFinds, query)]);
        Assert.True(SmartGroups.Searches(group));
        return SmartGroups.ItemsOf(vault, searched: true).Where(item => SmartGroups.Matches(group, item, DateTimeOffset.UtcNow, TimeZoneInfo.Utc)).Select(item => item.Name.Uuid!);
    }

    private Vault Seeded()
    {
        var vault = ClaimedVault.Create(VaultPath, _master);
        vault.AddEntry(new VaultEntry { Title = "Old", GroupPath = "Home", Notes = "SENTINEL-deleted" });
        vault.CreateEntry(
            new VaultEntry { Title = _router.Title, GroupPath = _router.GroupPath, Username = "admin", Password = "SENTINEL-history", Notes = "SENTINEL-notes" },
            [
                new FieldWrite("Region", "eu-west-1", Protect: false, FieldType.Text),
                new FieldWrite("Status page", "https://status.example.test", Protect: false, FieldType.Url),
                new FieldWrite("Support", "support@example.test", Protect: false, FieldType.Email),
                new FieldWrite("Warranty ends", "2031-05-17", Protect: false, FieldType.Date),
                new FieldWrite("Rented", "true", Protect: false, FieldType.Checkbox),
                new FieldWrite("Recovery codes", "SENTINEL-secret", Protect: true, FieldType.Secret),
                new FieldWrite("Serial", "SENTINEL-protected-text", Protect: true, FieldType.Text),
                new FieldWrite("Model", "SENTINEL-untyped", Protect: false),
                new FieldWrite("Manual", "SENTINEL-file", Protect: false, FieldType.File),
                new FieldWrite("Memo", "SENTINEL-memo", Protect: false, FieldType.Note),
            ],
            [],
            "otpauth://totp/SENTINEL-issuer:admin?secret=JBSWY3DPEHPK3PXP&issuer=SENTINEL-issuer");
        Assert.True(vault.AddAttachment(_router, "lease.pdf", new MemoryStream(Encoding.UTF8.GetBytes("SENTINEL-content")), out _));
        Assert.True(vault.SetFields(_router, [new FieldWrite("Linked", "{REF:P@I:00000000000000000000000000000000}", Protect: false, FieldType.Reference)]));
        vault.AddEntry(new VaultEntry { Title = "record", GroupPath = ReservedGroups.Tokens, Notes = "SENTINEL-reserved" });
        vault.Save();
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("Home", "Old")));
        vault.Save();
        vault.Dispose();

        ForeignEdit.Apply(VaultPath, _master, _router.Title, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc), entry =>
        {
            entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, "SENTINEL-password"));
            entry.Strings.Set("KPEX_PASSKEY_USERNAME", new ProtectedString(false, "SENTINEL-passkey"));
        });

        return ClaimedVault.Open(VaultPath, _master);
    }
}
