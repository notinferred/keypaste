using System.Security.Cryptography;
using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>The custom fields, attachments and one-time codes keypaste writes or reads are the ones KeePassXC reads or wrote.</summary>
/// <remarks>Which names keypaste refuses, what a listing shows and how a save is stamped are the tests' of those calls.</remarks>
[Trait("Level", "Process")]
public sealed class FieldsTests
{
    private static readonly EntryName _stripe = new("api", "Stripe");

    [Fact]
    public void A_new_field_is_protected_and_a_changed_plain_one_stays_plain_and_three_written_together_make_one_revision()
    {
        using var file = Seeded();
        using (var vault = file.Open())
        {
            Assert.True(vault.SetFields(_stripe, [new FieldWrite("STRIPE_SECRET_KEY", "sk-new"), new FieldWrite("plain", "plain-changed")]));
            vault.Save();
        }

        var entry = KeePassXcVault.Entry(file.Current(), "Stripe");
        Assert.True(KeePassXcVault.IsProtected(entry, "STRIPE_SECRET_KEY"));
        Assert.False(KeePassXcVault.IsProtected(entry, "plain"));
        Assert.Equal(["sk-new", "plain-changed"], KeePassXcCli.Show(file.Path_, "api/Stripe", "STRIPE_SECRET_KEY", "plain"));

        var before = Revisions(file);
        using (var vault = file.Open())
        {
            Assert.True(vault.SetFields(_stripe, [new FieldWrite("A", "three-a"), new FieldWrite("B", "three-b"), new FieldWrite("C", "three-c")]));
            vault.Save();
        }

        Assert.Equal(before + 1, Revisions(file));
        Assert.Equal(["three-a", "three-b", "three-c"], KeePassXcCli.Show(file.Path_, "api/Stripe", "A", "B", "C"));
    }

    [Fact]
    public void KeePassXC_reads_each_attachment_change_as_one_revision_and_its_own_attachment_stays_byte_for_byte()
    {
        using var file = Seeded();
        var own = Path.Combine(file.Directory_, "blob.bin");
        File.WriteAllBytes(own, RandomNumberGenerator.GetBytes(4096));
        KeePassXcCli.Run("attachment-import", file.Path_, "api/Stripe", "blob.bin", own);
        var added = RandomNumberGenerator.GetBytes(2048);
        var replaced = RandomNumberGenerator.GetBytes(3072);
        var before = Revisions(file);

        Change(file, vault => vault.AddAttachment(_stripe, "notes.bin", new MemoryStream(added), out _));
        Assert.Equal(added, Exported(file, "notes.bin"));
        Change(file, vault => vault.ReplaceAttachment(_stripe, "notes.bin", new MemoryStream(replaced), out _));
        Assert.Equal(replaced, Exported(file, "notes.bin"));
        Change(file, vault => vault.RemoveAttachment(_stripe, "notes.bin", out _));

        Assert.NotEqual(0, KeePassXcCli.Try(KeePassXcCli.Password, ["attachment-export", "-q", file.Path_, "api/Stripe", "notes.bin", Path.Combine(file.Directory_, "gone")]).Exit);
        Assert.Equal(before + 3, Revisions(file));
        Assert.Contains("<Key>notes.bin</Key>", KeePassXcCli.Export(file.Path_).ToString(System.Xml.Linq.SaveOptions.DisableFormatting), StringComparison.Ordinal);
        Assert.Equal(File.ReadAllBytes(own), Exported(file, "blob.bin"));

        var saved = Path.Combine(file.Directory_, "saved.bin");
        using (var vault = file.Open())
        {
            Assert.Equal(AttachmentSaveOutcome.Saved, vault.SaveAttachment(_stripe, "blob.bin", saved, out var failure));
        }

        Assert.Equal(File.ReadAllBytes(own), File.ReadAllBytes(saved));
        Assert.Equal(0, File.ReadAllBytes(file.Path_)[8]);
    }

    [Fact]
    public void Keypaste_gives_the_code_KeePassXC_gives_for_every_one_time_code_form_KeePassXC_reads()
    {
        using var file = new KeePassXcVault();
        var seed = Path.Combine(file.Directory_, "totp.xml");
        File.WriteAllText(seed, """
            <?xml version="1.0" encoding="utf-8" standalone="yes"?>
            <KeePassFile><Meta><Generator>keypaste-tests</Generator></Meta><Root><Group><UUID>AAAAAAAAAAAAAAAAAAAAAQ==</UUID><Name>Root</Name>
            <Group><UUID>AAAAAAAAAAAAAAAAAAAAAg==</UUID><Name>totp</Name>
            <Entry><UUID>AAAAAAAAAAAAAAAAAAAAEA==</UUID><String><Key>Title</Key><Value>Sha1</Value></String>
              <String><Key>otp</Key><Value ProtectInMemory="True">otpauth://totp/Sha1?secret=JBSWY3DPEHPK3PXP&amp;period=30&amp;digits=6&amp;issuer=fields</Value></String></Entry>
            <Entry><UUID>AAAAAAAAAAAAAAAAAAAAEQ==</UUID><String><Key>Title</Key><Value>Sha256</Value></String>
              <String><Key>otp</Key><Value ProtectInMemory="True">otpauth://totp/Sha256?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZA&amp;algorithm=SHA256&amp;digits=8</Value></String></Entry>
            <Entry><UUID>AAAAAAAAAAAAAAAAAAAAEg==</UUID><String><Key>Title</Key><Value>Steam</Value></String>
              <String><Key>otp</Key><Value ProtectInMemory="True">otpauth://totp/Steam?secret=JBSWY3DPEHPK3PXP&amp;encoder=steam&amp;digits=5</Value></String></Entry>
            <Entry><UUID>AAAAAAAAAAAAAAAAAAAAEw==</UUID><String><Key>Title</Key><Value>Pair</Value></String>
              <String><Key>TOTP Seed</Key><Value ProtectInMemory="True">JBSWY3DPEHPK3PXP</Value></String><String><Key>TOTP Settings</Key><Value>30;8</Value></String></Entry>
            <Entry><UUID>AAAAAAAAAAAAAAAAAAAAFA==</UUID><String><Key>Title</Key><Value>PairSteam</Value></String>
              <String><Key>TOTP Seed</Key><Value ProtectInMemory="True">JBSWY3DPEHPK3PXP</Value></String><String><Key>TOTP Settings</Key><Value>30;S</Value></String></Entry>
            <Entry><UUID>AAAAAAAAAAAAAAAAAAAAFQ==</UUID><String><Key>Title</Key><Value>KeeOtp</Value></String>
              <String><Key>otp</Key><Value ProtectInMemory="True">key=JBSWY3DPEHPK3PXP&amp;size=8&amp;step=30</Value></String></Entry>
            <Entry><UUID>AAAAAAAAAAAAAAAAAAAAFg==</UUID><String><Key>Title</Key><Value>KeePass2</Value></String>
              <String><Key>TimeOtp-Secret-Base32</Key><Value ProtectInMemory="True">JBSWY3DPEHPK3PXP</Value></String>
              <String><Key>TimeOtp-Algorithm</Key><Value>HMAC-SHA-256</Value></String><String><Key>TimeOtp-Length</Key><Value>7</Value></String></Entry>
            </Group></Group></Root></KeePassFile>
            """);
        Assert.Equal(0, KeePassXcCli.Try($"{KeePassXcCli.Password}\n{KeePassXcCli.Password}", ["import", "-q", "-p", seed, file.Path_]).Exit);

        // KeePassXC reads KeePass 2's TimeOtp-* fields from 2.7.10 on; before that it gives that item no code at all.
        var readsTimeOtp = KeePassXcCli.Version >= new Version(2, 7, 10);
        using var vault = file.Open();
        foreach (var title in new[] { "Sha1", "Sha256", "Steam", "Pair", "PairSteam", "KeeOtp" })
        {
            KeePassXcTotp.AssertSameCode(vault, new EntryName("totp", title), file.Path_);
        }

        if (readsTimeOtp)
        {
            KeePassXcTotp.AssertSameCode(vault, new EntryName("totp", "KeePass2"), file.Path_);
        }
        else
        {
            Assert.NotEqual(0, KeePassXcCli.Try(KeePassXcCli.Password, ["show", "-q", "-t", file.Path_, "totp/KeePass2"]).Exit);
        }
    }

    /// <summary>A card's or an identity's tag, which sets its protected fields' agent category, and its kind's icon are KeePassXC's own.</summary>
    [Theory]
    [InlineData(ItemKind.Card, ItemKinds.CardTag, "Number", 66)]
    [InlineData(ItemKind.Identity, ItemKinds.IdentityTag, "Passport number", 9)]
    public void KeePassXC_reads_a_cards_and_an_identitys_tag_icon_and_protected_field(ItemKind kind, string tag, string field, int icon)
    {
        using var file = new KeePassXcVault();
        using (var vault = file.Create())
        {
            vault.CreateEntry(new VaultEntry { Title = "Mine", Kind = kind }, [new FieldWrite(field, "4111 1111")], [tag]);
            vault.Save();
        }

        var entry = KeePassXcVault.Entry(file.Current(), "Mine");
        Assert.Equal(tag, (string?)entry.Element("Tags"));
        Assert.Equal(icon, (int?)entry.Element("IconID"));
        Assert.True(KeePassXcVault.IsProtected(entry, field));
        Assert.Equal(["4111 1111"], KeePassXcCli.Show(file.Path_, "Mine", field));

        using var reopened = file.Open();
        Assert.Equal(kind, reopened.Find(new EntryName(string.Empty, "Mine"))!.Kind);
    }

    /// <summary>One whole-item edit, a new title and fields renamed, added and unprotected among it, is one revision KeePassXC reads with each field's flag.</summary>
    [Fact]
    public void A_whole_item_edit_is_one_revision_KeePassXC_reads_with_each_fields_flag()
    {
        using var file = Seeded();
        Change(file, vault => vault.SetFields(_stripe, [new FieldWrite("SECRET", "s1")]));
        var before = Revisions(file);

        Change(file, vault => vault.EditItem(_stripe, new ItemEdit
        {
            Title = "Stripe live",
            Notes = "rotated",
            Fields = [new FieldEdit("plain", "region", "eu"), new FieldEdit("SECRET", "SECRET", Protect: false), new FieldEdit(null, "NEW_KEY", "nk")],
            AddedTags = ["work"],
        }).Outcome == ItemEditOutcome.Edited);

        var entry = KeePassXcVault.Entry(KeePassXcCli.Export(file.Path_), "Stripe live");
        Assert.False(KeePassXcVault.IsProtected(entry, "region"));
        Assert.False(KeePassXcVault.IsProtected(entry, "SECRET"));
        Assert.True(KeePassXcVault.IsProtected(entry, "NEW_KEY"));
        Assert.Null(KeePassXcVault.StringValue(entry, "plain"));
        Assert.Equal(["eu", "s1", "nk", "rotated", "stripe-pw"], KeePassXcCli.Show(file.Path_, "api/Stripe live", "region", "SECRET", "NEW_KEY", "Notes", "Password"));
        Assert.Contains("work", entry.Element("Tags")?.Value ?? string.Empty, StringComparison.Ordinal);

        var history = entry.Element("History")!.Elements("Entry").ToList();
        Assert.Equal(before + 1, history.Count);
        Assert.Equal("Stripe", KeePassXcVault.StringValue(history[^1], "Title"));
        Assert.Equal("plain-value", KeePassXcVault.StringValue(history[^1], "plain"));
    }

    /// <summary>Types and order are keypaste's own custom data: KeePassXC shows the values as ordinary attributes and keeps the data through its own edit.</summary>
    [Fact]
    public void KeePassXC_shows_typed_fields_as_ordinary_attributes_and_keeps_their_types_and_order_through_its_own_edit()
    {
        using var file = new KeePassXcVault();
        var item = new EntryName(string.Empty, "Typed");
        using (var vault = file.Create())
        {
            vault.CreateEntry(
                new VaultEntry { Title = "Typed" },
                [
                    new FieldWrite("Zone", "eu-west", Protect: false, Type: FieldType.Text),
                    new FieldWrite("GITHUB_TOKEN", "ghp-1", Type: FieldType.Secret),
                    new FieldWrite("Login page", "https://example.com", Protect: false, Type: FieldType.Url),
                    new FieldWrite("Account", "acct-1", Protect: false),
                ],
                []);
            vault.Save();
        }

        var written = KeePassXcVault.Entry(KeePassXcCli.Export(file.Path_), "Typed");
        Assert.True(KeePassXcVault.IsProtected(written, "GITHUB_TOKEN"));
        Assert.False(KeePassXcVault.IsProtected(written, "Login page"));
        Assert.Equal(["eu-west", "ghp-1", "https://example.com", "acct-1"], KeePassXcCli.Show(file.Path_, "Typed", "Zone", "GITHUB_TOKEN", "Login page", "Account"));

        KeePassXcCli.Run("edit", file.Path_, "Typed", "--notes", "edited in KeePassXC");

        using var reopened = file.Open();
        Assert.Equal("edited in KeePassXC", reopened.Find(item)!.Notes);
        Assert.Equal(
            [
                new EntryField("Zone", false, false) { Type = FieldType.Text },
                new EntryField("GITHUB_TOKEN", true, false) { Type = FieldType.Secret },
                new EntryField("Login page", false, false) { Type = FieldType.Url },
                new EntryField("Account", false, false),
            ],
            reopened.Fields(item));
        Assert.Equal(["eu-west", "ghp-1", "https://example.com", "acct-1"], new[] { "Zone", "GITHUB_TOKEN", "Login page", "Account" }.Select(field => reopened.ReadField(item, field)));
    }

    /// <summary>
    /// keepassxc-cli has no command for a custom attribute, so the field is written again through KeePassXC's own XML: exported,
    /// its value replaced, and imported by KeePassXC into a new database, which keeps keypaste's custom data as it was.
    /// </summary>
    [Theory]
    [InlineData("a secret now", null)]
    [InlineData("eu-west", FieldType.Text)]
    public void A_text_field_KeePassXC_writes_again_keeps_its_type_only_while_its_value_is_the_one_keypaste_typed(string value, FieldType? type)
    {
        using var file = new KeePassXcVault();
        using (var vault = file.Create())
        {
            vault.CreateEntry(new VaultEntry { Title = "Typed" }, [new FieldWrite("Zone", "eu-west", Protect: false, Type: FieldType.Text)], []);
            vault.Save();
        }

        var export = KeePassXcCli.Export(file.Path_);
        var zone = KeePassXcVault.Entry(export, "Typed").Elements("String").Single(field => (string?)field.Element("Key") == "Zone");
        zone.Remove();
        KeePassXcVault.Entry(export, "Typed").Add(new System.Xml.Linq.XElement("String", new System.Xml.Linq.XElement("Key", "Zone"), new System.Xml.Linq.XElement("Value", value)));
        var xml = Path.Combine(file.Directory_, "rewritten.xml");
        export.Save(xml);
        var rewritten = Path.Combine(file.Directory_, "rewritten.kdbx");
        var (exit, _, error) = KeePassXcCli.Try($"{KeePassXcCli.Password}\n{KeePassXcCli.Password}", ["import", "-q", "-p", xml, rewritten]);
        Assert.True(exit == 0, $"keepassxc-cli import exited {exit}: {error}");
        Assert.Contains("keypaste.fields", KeePassXcCli.Export(rewritten).ToString(), StringComparison.Ordinal);

        using var reopened = ClaimedVault.Open(rewritten, KeePassXcCli.Password);
        var item = new EntryName(string.Empty, "Typed");
        Assert.Equal(value, reopened.ReadField(item, "Zone"));
        Assert.Equal(type, Assert.Single(reopened.Fields(item)!).Type);
    }

    /// <summary>
    /// Restoring a revision KeePassXC made gives back the types that revision kept: KeePassXC 2.7.12 on macOS copies no custom data into
    /// the revisions it makes, so every field reads untyped, while other builds copy it, and the types come back with values they still match.
    /// </summary>
    [Fact]
    public void Restoring_a_revision_KeePassXC_made_reads_every_field_untyped()
    {
        using var file = new KeePassXcVault();
        var item = new EntryName(string.Empty, "Typed");
        using (var vault = file.Create())
        {
            vault.CreateEntry(new VaultEntry { Title = "Typed" }, [new FieldWrite("Zone", "eu-west", Protect: false, Type: FieldType.Text), new FieldWrite("API_KEY", "k1", Type: FieldType.Secret)], []);
            vault.Save();
        }

        KeePassXcCli.Run("edit", file.Path_, "Typed", "--notes", "first");
        KeePassXcCli.Run("edit", file.Path_, "Typed", "--notes", "second");

        var kept = System.Xml.Linq.Extensions.Elements(KeePassXcCli.Export(file.Path_).Descendants("History"), "Entry")
            .Single(entry => KeePassXcVault.StringValue(entry, "Notes") == "first")
            .Descendants("Key").Any(key => key.Value == "keypaste.fields");

        using var reopened = file.Open();
        var revision = reopened.ReadHistory(item)!.ToList().FindIndex(candidate => candidate.Fields.Notes == "first");
        Assert.True(revision >= 0, "KeePassXC kept no revision with the first notes");
        Assert.True(reopened.RestoreRevision(item, revision));

        Assert.Equal(
            kept
                ? [new EntryField("Zone", false, false) { Type = FieldType.Text }, new EntryField("API_KEY", true, false) { Type = FieldType.Secret }]
                : [new EntryField("API_KEY", true, false), new EntryField("Zone", false, false)],
            reopened.Fields(item));
    }

    /// <summary>
    /// KeePassXC resolves the <c>{REF:}</c> keypaste writes and keeps it, and the <c>kp:///</c> reference to a custom field, as written
    /// through its own edit; keypaste follows both, and a <c>{REF:}</c> KeePassXC wrote, to the source's value.
    /// </summary>
    [Fact]
    public void KeePassXC_resolves_and_keeps_the_references_keypaste_writes_and_keypaste_follows_one_KeePassXC_wrote()
    {
        using var file = new KeePassXcVault();
        var demo = new EntryName("api", "demo");
        string reference;
        string custom;
        string uuid;

        using (var vault = file.Create())
        {
            vault.AddEntry(new VaultEntry { GroupPath = "api", Title = "Stripe", Username = "acct_1", Password = "sk-live-1" });
            Assert.True(vault.SetFields(_stripe, [new FieldWrite("Secret key", "sk-custom-1")]));
            uuid = vault.EntryUuid(_stripe)!;
            reference = FieldReferences.To(_stripe with { Uuid = uuid }, "password");
            custom = FieldReferences.To(_stripe with { Uuid = uuid }, "Secret key");
            vault.CreateEntry(new VaultEntry { GroupPath = "api", Title = "demo", Password = reference }, [new FieldWrite("STRIPE_KEY", custom, Protect: false, Type: FieldType.Reference)], []);
            vault.Save();
        }

        Assert.Equal($"{{REF:P@I:{uuid}}}", reference);
        Assert.Equal(["sk-live-1"], KeePassXcCli.Show(file.Path_, "api/demo", "Password"));

        KeePassXcCli.Run("edit", file.Path_, "api/demo", "--notes", "edited in KeePassXC");
        KeePassXcCli.Run("add", file.Path_, "api/written", "-u", $"{{REF:U@I:{uuid}}}");

        var kept = KeePassXcCli.Export(file.Path_).Descendants("Entry").Single(entry => entry.Parent?.Name == "Group" && KeePassXcVault.StringValue(entry, "Title") == "demo");
        Assert.Equal(reference, KeePassXcVault.StringValue(kept, "Password"));
        Assert.Equal(custom, KeePassXcVault.StringValue(kept, "STRIPE_KEY"));

        using var reopened = file.Open();
        Assert.Equal("edited in KeePassXC", reopened.Find(demo)!.Notes);
        Assert.Equal(FieldType.Reference, Assert.Single(reopened.Fields(demo)!).Type);
        Assert.Equal(SavedRead.Current, reopened.ReadSavedLogin(reopened.EntryUuid(demo)!, out var login));
        Assert.Equal("sk-live-1", login!.Password.Value);
        Assert.Equal(SavedRead.Current, reopened.ReadSavedLogin(reopened.EntryUuid(new EntryName("api", "written"))!, out var written));
        Assert.Equal("acct_1", written!.Username.Value);
        var followed = reopened.FollowReference(demo, "STRIPE_KEY")!;
        Assert.Equal(("api/Stripe", "Secret key", "sk-custom-1"), (EntryName.Shown(followed.Source!), followed.Field, followed.Value));
    }

    /// <summary>Notes with Windows line breaks are saved as KeePassXC reads them, and keep every line through its own save.</summary>
    [Fact]
    public void Notes_with_Windows_line_breaks_keep_every_line_in_KeePassXC()
    {
        using var file = Seeded();
        Change(file, vault => vault.EditItem(_stripe, new ItemEdit { Notes = "one\r\ntwo\rthree" }).Outcome == ItemEditOutcome.Edited);
        Assert.Equal("one\ntwo\nthree", KeePassXcVault.StringValue(KeePassXcVault.Entry(file.Current(), "Stripe"), "Notes"));

        KeePassXcCli.Run("edit", file.Path_, "-u", "edited-in-keepassxc", "api/Stripe");

        Change(file, vault => vault.SetFields(_stripe, [new FieldWrite("plain", "plain-changed")]));
        using var reopened = file.Open();
        Assert.Equal(("one\ntwo\nthree", "edited-in-keepassxc"), (reopened.Find(_stripe)!.Notes, reopened.Find(_stripe)!.Username));
    }

    /// <summary>Text of only blanks, and a carriage return in another program's data, are what KeePassXC reads; it keeps the blanks through its own save.</summary>
    [Fact]
    public void Blank_values_and_a_carriage_return_are_read_by_KeePassXC_as_they_are()
    {
        using var file = Seeded();
        ForeignEdit.InFile(file.Path_, KeePassXcCli.Password, database =>
            database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe("Title") == "Stripe").CustomData.Set("other program", "one\rtwo"));
        Change(file, vault => vault.EditItem(_stripe, new ItemEdit { Notes = " \t" }).Outcome == ItemEditOutcome.Edited);
        Change(file, vault => vault.SetFields(_stripe, [new FieldWrite("plain", "  ")]));

        // Read as text, since an XML parser leaves out what is only blank unless it is told not to.
        var export = KeePassXcCli.Run("export", file.Path_, "-f", "xml");
        Assert.Contains("<Value> \t</Value>", export, StringComparison.Ordinal);
        Assert.Contains("<Value>  </Value>", export, StringComparison.Ordinal);
        Assert.Equal("one\rtwo", ForeignEdit.Read(file.Path_, KeePassXcCli.Password, database =>
            database.RootGroup.GetEntries(true).Single(held => held.Strings.ReadSafe("Title") == "Stripe").CustomData.Get("other program")));

        KeePassXcCli.Run("edit", file.Path_, "-u", "edited-in-keepassxc", "api/Stripe");

        using var reopened = file.Open();
        Assert.Equal((" \t", "  ", "edited-in-keepassxc"), (reopened.Find(_stripe)!.Notes, reopened.ReadField(_stripe, "plain"), reopened.Find(_stripe)!.Username));
    }

    private static KeePassXcVault Seeded()
    {
        var file = new KeePassXcVault();
        using var vault = file.Create();
        vault.AddEntry(new VaultEntry { GroupPath = "api", Title = "Stripe", Password = "stripe-pw" });
        vault.Save();
        vault.SetFields(_stripe, [new FieldWrite("plain", "plain-value", Protect: false)]);
        vault.Save();
        return file;
    }

    private static void Change(KeePassXcVault file, Func<Vault, bool> change)
    {
        using var vault = file.Open();
        Assert.True(change(vault));
        vault.Save();
    }

    private static int Revisions(KeePassXcVault file) =>
        KeePassXcCli.Export(file.Path_).Descendants("Entry")
            .First(e => KeePassXcVault.StringValue(e, "Title") == "Stripe")
            .Element("History")?.Elements("Entry").Count() ?? 0;

    private static byte[] Exported(KeePassXcVault file, string attachment)
    {
        var path = Path.Combine(file.Directory_, $"{attachment}.{Guid.NewGuid():n}");
        KeePassXcCli.Run("attachment-export", file.Path_, "api/Stripe", attachment, path);
        return File.ReadAllBytes(path);
    }
}
