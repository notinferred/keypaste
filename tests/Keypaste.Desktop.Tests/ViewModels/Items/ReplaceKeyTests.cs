using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// Another private key or certificate in place of the one an item holds, on the secret path (CONTRIBUTING): that one field changes, as one revision whose old value
/// stays in the history; nothing of the file but its key is kept; and a half that no longer fits is said.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ReplaceKeyTests : IDisposable
{
    private const string _unfit = "The new key doesn't fit what this item keeps beside it: Public key. Replace that too, or undo.";
    private const string _unsure = "keypaste can't tell whether this private key and what is kept with it belong together. Check them before you use them.";

    private static readonly EntryName _ssh = new(string.Empty, "deploy");
    private static readonly EntryName _tls = new(string.Empty, "api.acme.dev");

    private readonly TempVault _temp = new();
    private readonly FakeVaultFilePicker _picker = new();
    private readonly string _files = Directory.CreateTempSubdirectory("keypaste-replace-key-").FullName;
    private readonly ECDsa _old = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _new = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public ReplaceKeyTests()
    {
        using var vault = ClaimedVault.Open(_temp.Path_, TempVault.Password);
        vault.AddEntry(new VaultEntry { Title = _ssh.Title, Notes = "ours" });
        vault.SetFields(_ssh, [new FieldWrite("Private key", Pem(_old), Type: FieldType.PrivateKey), new FieldWrite("Public key", _old.ExportSubjectPublicKeyInfoPem(), Protect: false, Type: FieldType.Text), new FieldWrite("Passphrase", "SENTINEL-PASSPHRASE")]);
        vault.AddEntry(new VaultEntry { Title = _tls.Title });
        vault.SetFields(_tls, [new FieldWrite("Certificate", Certificate(_old), Type: FieldType.Certificate), new FieldWrite("Private key", Pem(_old), Type: FieldType.PrivateKey)]);
        vault.Save();
    }

    public void Dispose()
    {
        _old.Dispose();
        _new.Dispose();
        _temp.Dispose();
        Directory.Delete(_files, recursive: true);
    }

    [Fact]
    public async Task A_pasted_key_replaces_that_one_field_and_the_old_one_stays_in_history()
    {
        using var context = Open();
        var detail = context.Open(_ssh);
        var before = context.Vault.ReadHistory(_ssh)!.Count;
        context.Clipboard.Plant($"{Certificate(_new)}\n{Pem(_new)}\n");

        await Key(detail).PasteKeyCommand!.PressAsync();

        Assert.Equal(Pem(_new) + "\n", context.Vault.ReadField(_ssh, "Private key"));
        Assert.Equal(("ours", "SENTINEL-PASSPHRASE", _old.ExportSubjectPublicKeyInfoPem()), (detail.Notes, context.Vault.ReadField(_ssh, "Passphrase"), context.Vault.ReadField(_ssh, "Public key")));
        Assert.Equal(before + 1, context.Vault.ReadHistory(_ssh)!.Count);
        Assert.True(Key(detail).IsProtected);
        Assert.Equal(FieldType.PrivateKey, Key(detail).StoredType);
        Assert.Equal("Private key replaced · the old one is kept in History", context.Entries.Notice);
        Assert.False(context.Entries.NoticeIsDeletion);
        Assert.Equal(_unfit, context.Entries.Error);
        Assert.DoesNotContain("BEGIN", context.Entries.Notice + context.Entries.Error, StringComparison.Ordinal);

        await context.Entries.UndoCommand.PressAsync();
        Assert.Equal(Pem(_old), context.Vault.ReadField(_ssh, "Private key"));
        Assert.Null(context.Entries.Error);
    }

    [Fact]
    public async Task An_imported_key_leaves_nothing_of_its_file_in_the_vault()
    {
        using var context = Open();
        var detail = context.Open(_ssh);
        _picker.KeyFilePath = Chosen("SENTINEL-FILE.pem", Pem(_new));

        await Key(detail).ImportKeyCommand!.PressAsync();

        Assert.Equal(Pem(_new) + "\n", context.Vault.ReadField(_ssh, "Private key"));
        Assert.All(context.Vault.ReadEntries().Where(entry => entry.Title == _ssh.Title), entry =>
            Assert.DoesNotContain("SENTINEL-FILE", entry.Notes + entry.Username + entry.Url, StringComparison.Ordinal));
        Assert.Equal(["Private key", "Public key", "Passphrase"], context.Vault.Fields(_ssh)!.Select(field => field.Name));
        Assert.DoesNotContain("SENTINEL-FILE", context.Entries.Notice + context.Entries.Error, StringComparison.Ordinal);
        Assert.True(File.Exists(_picker.KeyFilePath));
    }

    [Fact]
    public async Task What_holds_no_single_key_changes_nothing_and_says_why()
    {
        using var context = Open();
        var detail = context.Open(_ssh);
        var before = File.ReadAllBytes(_temp.Path_);

        foreach (var pasted in new[] { "SENTINEL-NOT-A-KEY", Certificate(_new), Pem(_new) + "\n" + Pem(_old) })
        {
            context.Clipboard.Plant(pasted);
            await Key(detail).PasteKeyCommand!.PressAsync();
            Assert.StartsWith("The clipboard doesn't hold one whole private key, so nothing changed.", context.Entries.Error, StringComparison.Ordinal);
            _picker.KeyFilePath = Chosen("chosen", pasted);
            await Key(detail).ImportKeyCommand!.PressAsync();
            Assert.StartsWith("That file doesn't hold one whole private key keypaste can read, so nothing changed.", context.Entries.Error, StringComparison.Ordinal);
        }

        _picker.KeyFilePath = null;
        await Key(detail).ImportKeyCommand!.PressAsync();
        context.Clipboard.ReadFails = true;
        await Key(detail).PasteKeyCommand!.PressAsync();
        Assert.Equal("The clipboard could not be read. Copy it again, then paste.", context.Entries.Error);

        Assert.Equal(before, File.ReadAllBytes(_temp.Path_));
        Assert.False(context.Entries.CanUndo);
    }

    /// <summary>A key damaged on its way here, as from a settings file or a selection that missed a line, never takes a good one's place.</summary>
    [Theory]
    [InlineData("cut")]
    [InlineData("changed")]
    [InlineData("written out")]
    public async Task A_broken_key_never_replaces_a_good_one(string how)
    {
        var good = Pem(_new);
        var broken = how switch
        {
            "cut" => string.Join('\n', good.Split('\n').Where((_, line) => line != 1)),
            "changed" => $"{good[..60]}{(good[60] == 'A' ? 'B' : 'A')}{good[61..]}",
            _ => good.Replace("\n", "\\n", StringComparison.Ordinal),
        };
        using var context = Open();
        var detail = context.Open(_ssh);
        var before = File.ReadAllBytes(_temp.Path_);
        context.Clipboard.Plant(broken);
        _picker.KeyFilePath = Chosen("chosen", broken);

        foreach (var command in new[] { Key(detail).PasteKeyCommand!, Key(detail).ImportKeyCommand! })
        {
            await command.PressAsync();
            Assert.Equal(before, File.ReadAllBytes(_temp.Path_));
            Assert.False(context.Entries.CanUndo);
            Assert.Contains("so nothing changed", context.Entries.Error, StringComparison.Ordinal);
            Assert.Equal(how == "written out", context.Entries.Error!.StartsWith("This key's line breaks are missing, so nothing changed. Copy it again from its own file.", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_kind_of_key_keypaste_does_not_know_is_not_called_broken()
    {
        using var context = Open();
        var detail = context.Open(_ssh);
        context.Clipboard.Plant(DemoKeys.OfUnknownKind);
        _picker.KeyFilePath = Chosen("chosen", DemoKeys.OfUnknownKind);

        foreach (var command in new[] { Key(detail).PasteKeyCommand!, Key(detail).ImportKeyCommand! })
        {
            await command.PressAsync();
            Assert.Equal(Pem(_old), context.Vault.ReadField(_ssh, "Private key"));
            Assert.Equal("keypaste doesn't know this kind of key, so nothing changed. To use it anyway, open Edit.", context.Entries.Error);
        }
    }

    [Fact]
    public async Task The_same_key_again_writes_nothing()
    {
        using var context = Open();
        var detail = context.Open(_ssh);
        context.Clipboard.Plant(Pem(_new));
        await Key(detail).PasteKeyCommand!.PressAsync();
        var before = File.ReadAllBytes(_temp.Path_);

        // As a held key pastes it, with the notice of the first paste still up.
        await Key(detail).PasteKeyCommand!.PressAsync();
        Assert.Equal(_unfit, context.Entries.Error);
        Assert.Equal("Private key replaced · the old one is kept in History", context.Entries.Notice);

        context.Entries.DismissNoticeCommand.Press();
        context.Clipboard.Plant(Pem(_new).ReplaceLineEndings("\r\n"));
        await Key(detail).PasteKeyCommand!.PressAsync();

        Assert.Equal(before, File.ReadAllBytes(_temp.Path_));
        Assert.Equal("Private key already holds that one, so nothing changed. " + _unfit, context.Entries.Error);
    }

    [Fact]
    public async Task The_same_key_again_is_said_to_be_held_once_another_notice_is_up()
    {
        using var context = Open();
        var detail = context.Open(_ssh);
        context.Clipboard.Plant(Pem(_new));
        await Key(detail).PasteKeyCommand!.PressAsync();
        detail.Fields.Single(field => field.Name == "Passphrase").RemoveCommand!.Press();
        await detail.ConfirmRemoveFieldCommand.PressAsync();

        await Key(detail).PasteKeyCommand!.PressAsync();

        Assert.Equal("Private key already holds that one, so nothing changed. " + _unfit, context.Entries.Error);
    }

    [Fact]
    public async Task An_item_that_is_gone_is_said_to_be()
    {
        using var context = Open();
        var detail = context.Open(_ssh);
        var key = Key(detail);
        context.Clipboard.Plant(Pem(_new));
        context.Vault.RemoveEntry(_ssh, out _);

        await key.PasteKeyCommand!.PressAsync();

        Assert.Equal("'deploy' is no longer in this vault. Choose another item.", context.Entries.Error);
    }

    [Fact]
    public async Task A_field_removed_meanwhile_comes_back_as_a_private_key()
    {
        using var context = Open();
        var detail = context.Open(_ssh);
        context.Clipboard.Plant(Pem(_new));
        Assert.True(context.Vault.RemoveField(_ssh, "Private key"));

        await Key(detail).PasteKeyCommand!.PressAsync();

        var field = context.Vault.Fields(_ssh)!.Single(field => field.Name == "Private key");
        Assert.Equal((FieldType.PrivateKey, true), (field.Type, field.IsProtected));
    }

    [Fact]
    public async Task An_empty_public_key_beside_it_raises_no_doubt()
    {
        using var context = Open();
        Assert.True(context.Vault.SetFields(_ssh, [new FieldWrite("Public key", string.Empty)]));
        var detail = context.Open(_ssh);
        context.Clipboard.Plant(Pem(_new));

        await Key(detail).PasteKeyCommand!.PressAsync();

        Assert.Null(context.Entries.Error);
    }

    [Fact]
    public async Task A_certificate_after_its_issuer_in_the_file_still_fits_its_key()
    {
        using var context = Open();
        var detail = context.Open(_tls);
        _picker.KeyFilePath = Chosen("chain.pem", $"{Certificate(_new)}\n{Certificate(_old)}\n");

        await detail.ReplaceCertificateCommand.PressAsync();

        Assert.Equal("Certificate replaced · the old one is kept in History", context.Entries.Notice);
        Assert.Null(context.Entries.Error);
    }

    /// <summary>A replacement that isn't made leaves nothing to save: the file is as it was, and the vault isn't marked as changed.</summary>
    [Theory]
    [InlineData("no key")]
    [InlineData("broken")]
    [InlineData("no line breaks")]
    [InlineData("unknown kind")]
    [InlineData("the same key")]
    [InlineData("unreadable clipboard")]
    [InlineData("unreadable file")]
    [InlineData("item gone")]
    [InlineData("not kept in history")]
    public async Task A_refusal_leaves_nothing_to_save(string why)
    {
        using var context = Open();

        for (var part = 0; why == "not kept in history" && part < 2; part++)
        {
            foreach (var item in new[] { _ssh, _tls })
            {
                using var content = new MemoryStream(RandomNumberGenerator.GetBytes(3_500_000));
                Assert.True(context.Vault.AddAttachment(item, $"{part}.bin", content, out _));
            }
        }

        var detail = context.Open(_ssh);
        var key = Key(detail);

        if (why == "item gone")
        {
            context.Vault.RemoveEntry(_ssh, out _);
        }

        Assert.Equal(WriteOutcome.Saved, (await context.Session.WriteAsync(_ => true, changed => changed)).Outcome);
        var before = File.ReadAllBytes(_temp.Path_);
        var text = why switch
        {
            "no key" => "hunter2",
            "broken" => string.Join('\n', Pem(_new).Split('\n').Where((_, line) => line != 1)),
            "no line breaks" => Pem(_new).Replace("\n", "\\n", StringComparison.Ordinal),
            "unknown kind" => DemoKeys.OfUnknownKind,
            "the same key" => Pem(_old),
            _ => Pem(_new),
        };
        context.Clipboard.Plant(text);
        context.Clipboard.ReadFails = why == "unreadable clipboard";
        _picker.KeyFilePath = why == "unreadable file" ? Path.Combine(_files, "missing") : Chosen("chosen", text);

        foreach (var command in why switch { "unreadable clipboard" => [key.PasteKeyCommand!], "unreadable file" => [key.ImportKeyCommand!], _ => new[] { key.PasteKeyCommand!, key.ImportKeyCommand! } })
        {
            await command.PressAsync();
            Assert.NotNull(context.Entries.Error);
            Assert.False(context.Session.HasUnsaved);
            Assert.Equal(before, File.ReadAllBytes(_temp.Path_));
        }

        if (why is "item gone" or "the same key" or "unreadable clipboard")
        {
            return;
        }

        var certificate = context.Open(_tls);
        _picker.KeyFilePath = why == "not kept in history" ? Chosen("new.pem", Certificate(_new)) : Chosen("chosen", "hunter2");
        await certificate.ReplaceCertificateCommand.PressAsync();
        Assert.NotNull(context.Entries.Error);
        Assert.False(context.Session.HasUnsaved);
        Assert.Equal(before, File.ReadAllBytes(_temp.Path_));
    }

    /// <summary>Nothing asks before a replacement, so a key the vault's limits would drop from history is never written over.</summary>
    [Fact]
    public async Task A_key_history_would_not_keep_is_left_as_it_is()
    {
        using var context = Open();
        var part = RandomNumberGenerator.GetBytes(3_500_000);

        foreach (var name in new[] { "one.bin", "two.bin" })
        {
            using var content = new MemoryStream(part);
            Assert.True(context.Vault.AddAttachment(_ssh, name, content, out _));
        }

        var detail = context.Open(_ssh);
        context.Clipboard.Plant(Pem(_new));

        await Key(detail).PasteKeyCommand!.PressAsync();

        Assert.Equal(Pem(_old), context.Vault.ReadField(_ssh, "Private key"));
        Assert.Equal("This vault wouldn't keep the old Private key in the item's history, so nothing changed. To replace it for good, open Edit.", context.Entries.Error);
        Assert.False(context.Entries.CanUndo);
    }

    [Fact]
    public async Task A_field_that_held_nothing_says_the_key_was_added()
    {
        using var context = Open();
        Assert.True(context.Vault.SetFields(_ssh, [new FieldWrite("Private key", string.Empty)]));
        var detail = context.Open(_ssh);
        context.Clipboard.Plant(Pem(_new));

        await Key(detail).PasteKeyCommand!.PressAsync();

        Assert.Equal(Pem(_new) + "\n", context.Vault.ReadField(_ssh, "Private key"));
        Assert.Equal("Private key added", context.Entries.Notice);
    }

    [Fact]
    public async Task A_renewed_certificate_of_the_same_key_is_taken_without_a_warning()
    {
        using var context = Open();
        var detail = context.Open(_tls);
        Assert.True(detail.OffersReplaceCertificate);
        var renewed = Certificate(_old);
        _picker.KeyFilePath = Chosen("renewed.crt", renewed);

        await detail.ReplaceCertificateCommand.PressAsync();

        Assert.Equal(renewed.Trim(), context.Vault.ReadField(_tls, "Certificate")!.Trim());
        Assert.Equal(Pem(_old), context.Vault.ReadField(_tls, "Private key"));
        Assert.Null(context.Entries.Error);
        Assert.Equal("Certificate replaced · the old one is kept in History", context.Entries.Notice);
    }

    [Fact]
    public async Task The_list_and_the_details_follow_a_replaced_certificate()
    {
        using var context = Open();
        Assert.True(context.Vault.SetFields(_tls, [new FieldWrite("Certificate", Certificate(_old, days: 10))]));
        context.Entries.Reload();
        var detail = context.Open(_tls);
        Assert.DoesNotContain(",", detail.ChangedLine, StringComparison.Ordinal);
        Assert.True(context.Entries.Selected!.ExpiresSoon);
        _picker.KeyFilePath = Chosen("other.pem", Certificate(_new));

        await detail.ReplaceCertificateCommand.PressAsync();

        Assert.False(context.Entries.Selected!.ExpiresSoon);
        Assert.Same(detail, context.Entries.Detail);
        Assert.EndsWith(", by you", detail.ChangedLine, StringComparison.Ordinal);
        Assert.Equal("This certificate doesn't fit the private key kept with it. Replace the key too, or undo.", context.Entries.Error);
    }

    [Fact]
    public async Task A_certificate_of_another_key_is_taken_and_said_not_to_fit_without_the_key_beside_it()
    {
        using var context = Open();
        var detail = context.Open(_tls);
        _picker.KeyFilePath = Chosen("other.pem", $"{Certificate(_new)}\n{Pem(_new)}\n");

        await detail.ReplaceCertificateCommand.PressAsync();

        Assert.DoesNotContain("PRIVATE KEY", context.Vault.ReadField(_tls, "Certificate"), StringComparison.Ordinal);
        Assert.Equal(Pem(_old), context.Vault.ReadField(_tls, "Private key"));
        Assert.Equal("This certificate doesn't fit the private key kept with it. Replace the key too, or undo. The file holds a private key too, which keypaste left out.", context.Entries.Error);
    }

    [Fact]
    public async Task A_key_that_asks_for_a_passphrase_is_taken_and_said_to_be_unchecked()
    {
        using var context = Open();
        var detail = context.Open(_tls);
        context.Clipboard.Plant(_new.ExportEncryptedPkcs8PrivateKeyPem("SENTINEL-PASSPHRASE", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)));

        await Key(detail).PasteKeyCommand!.PressAsync();

        Assert.StartsWith("-----BEGIN ENCRYPTED PRIVATE KEY-----", context.Vault.ReadField(_tls, "Private key"), StringComparison.Ordinal);
        Assert.Equal(_unsure, context.Entries.Error);
    }

    [Fact]
    public void A_key_is_offered_no_generated_password_and_nothing_while_the_item_is_edited()
    {
        using var context = Open();
        var detail = context.Open(_ssh);
        Assert.False(Key(detail).GenerateCommand.CanExecute(null));
        Assert.True(Key(detail).PasteKeyCommand!.CanExecute(null));
        Assert.False(detail.OffersReplaceCertificate);
        Assert.Null(detail.Fields.Single(field => field.Name == "Passphrase").PasteKeyCommand);

        var key = Key(detail);
        detail.EditCommand.Press();
        Assert.False(key.PasteKeyCommand!.CanExecute(null));
        Assert.False(key.ImportKeyCommand!.CanExecute(null));
    }

    private static EntryFieldRow Key(EntryDetailViewModel detail) => detail.Fields.Single(field => field.Name == "Private key");

    private static string Pem(ECDsa key) => key.ExportPkcs8PrivateKeyPem();

    private static string Certificate(ECDsa key, int days = 90)
    {
        using var certificate = new CertificateRequest("CN=api.acme.dev", key, HashAlgorithmName.SHA256).CreateSelfSigned(AppClock.Start.AddDays(-1), AppClock.Start.AddDays(days));
        return certificate.ExportCertificatePem();
    }

    private UnlockedScreens Open() => new(_temp.Path_, TempVault.Password, picker: _picker);

    private string Chosen(string name, string text)
    {
        var path = Path.Combine(_files, name);
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }
}
