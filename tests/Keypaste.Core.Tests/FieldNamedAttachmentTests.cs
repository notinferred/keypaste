using Keypaste.Core.Online;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A text field called <c>attachment</c>, a word a request uses for a real attachment, is decided by its own stored type in a run, an
/// export and a share, and an attachment of its item is never given for it.
/// </summary>
[Trait("Level", "Integration")]
public sealed class FieldNamedAttachmentTests : IDisposable
{
    private const string _name = CredentialFields.Attachment;
    private const string _text = "SENTINEL-NAMED-TEXT";

    // RFC 6238 Appendix B's SHA-1 seed in base32.
    private const string _setupKey = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
    private static readonly byte[] _file = "SENTINEL-NAMED-FILE"u8.ToArray();

    // A lower-case field is a variable only on the item titled with it.
    private static readonly EntryName _item = new("env/acme-api", _name);

    private readonly ShareFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(_name, FieldType.PrivateKey)]
    [InlineData(_name, FieldType.OneTimeCode)]
    [InlineData(_name, FieldType.Secret)]
    [InlineData(CredentialFields.Totp, FieldType.PrivateKey)]
    [InlineData(CredentialFields.Totp, FieldType.Secret)]
    public void The_stored_type_decides_a_held_field_whatever_its_name(string field, FieldType type)
    {
        using var vault = _fixture.Open();
        vault.CreateEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title }, [new FieldWrite(field, _setupKey, Protect: true, type)], []);

        Assert.Equal(type, vault.TypeOfCustom(_item, field));
        Assert.Equal(type, FieldTypes.OfCustom(field, ItemKind.None, type, isProtected: true));
        Assert.Equal(FieldType.Secret, FieldTypes.OfCustom(field, ItemKind.None, stored: null, isProtected: false));
    }

    /// <summary>A listing names a standard field and the current code by those words, so a custom field of the same name never lends them its type.</summary>
    [Fact]
    public void A_listing_types_its_own_words_and_not_a_custom_field_called_the_same()
    {
        var listed = new ListedEntry(_item, ["username", "totp", "TOKEN"], [])
        {
            Types = new Dictionary<string, FieldType>(StringComparer.Ordinal)
            {
                ["username"] = FieldType.PrivateKey,
                ["totp"] = FieldType.Text,
                ["TOKEN"] = FieldType.Certificate,
            },
        };

        Assert.Equal([FieldType.Text, FieldType.OneTimeCode, FieldType.Certificate], listed.Fields.Select(listed.TypeOf));
    }

    /// <summary>What this computer records of a custom field called <c>username</c> never decides the item's own username.</summary>
    [Fact]
    public void A_custom_field_called_like_a_standard_one_is_never_recorded()
    {
        var ledger = new TypeLedger();

        Assert.Equal(FieldType.PrivateKey, ledger.Effective("00", "username", FieldType.PrivateKey));
        Assert.Empty(ledger.Seen);
        Assert.Equal(FieldType.PrivateKey, ledger.Effective("00", _name, FieldType.PrivateKey));
        Assert.Single(ledger.Seen);
    }

    [Fact]
    public void A_run_and_an_export_get_the_text_beside_an_attachment()
    {
        using var vault = Open(FieldType.Secret, _text, "SSH_KEY");

        var run = EnvResolution.Resolve(vault, "acme", "dev", _fixture.Clock);
        var export = EnvResolution.ListFilled(vault, "acme", "dev", _fixture.Clock, out var refused);

        Assert.Equal(EnvOutcome.Resolved, run.Outcome);
        Assert.Equal(new EnvVariable(_name, _text), run.VariableOf(_name));
        var file = run.VariableOf("SSH_KEY")!;
        Assert.True(file.IsFile);
        Assert.Equal(_file, Convert.FromBase64String(file.Value));
        Assert.Equal([new EnvVariable(_name, _text)], export.Variables);
        Assert.Empty(refused);
    }

    /// <summary>One name for a text variable and a File variable is a clash the person settles, never one given for the other.</summary>
    [Fact]
    public void A_run_gives_neither_when_the_attachment_has_the_fields_name()
    {
        using var vault = Open(FieldType.Secret, _text, _name);

        var run = EnvResolution.Resolve(vault, "acme", "dev", _fixture.Clock);

        Assert.NotEqual(EnvOutcome.Resolved, run.Outcome);
        Assert.Empty(run.Variables);
        Assert.Equal([_name, CredentialFields.AttachmentSubject(_name)], Assert.Single(run.Clashes).Holders.Select(holder => holder.Source.Field).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(FieldType.PrivateKey, "private key")]
    [InlineData(FieldType.OneTimeCode, "one-time code")]
    public void A_run_an_export_and_a_share_never_give_what_the_type_keeps(FieldType type, string word)
    {
        using var vault = Open(type, _setupKey, _name);

        var run = EnvResolution.Resolve(vault, "acme", "dev", _fixture.Clock);
        var export = EnvResolution.ListFilled(vault, "acme", "dev", _fixture.Clock, out _);

        Assert.DoesNotContain(run.Variables.Concat(export.Variables), variable => variable.Value.Contains(_setupKey, StringComparison.Ordinal));
        Assert.Contains(word, ShareService.Unshareable(vault, _item, _name), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(_name)]
    [InlineData(ShareService.WholeItem)]
    public async Task A_share_seals_the_text_and_never_the_attachment(string field)
    {
        using var vault = Open(FieldType.Secret, _text, _name);

        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(_item, field), CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.True(ShareAddress.TryRead(outcome.Link!, out var address));
        var opened = await new ShareOpener(new ShareClient(_fixture.Server, ShareEndpoint.Default)).OpenAsync(address, null, null, CancellationToken.None);
        Assert.Equal([(_name, _text, FieldType.Secret)], opened.Payload!.Fields.Select(sealedField => (sealedField.Name, sealedField.Value, sealedField.Type)));
    }

    /// <summary>A vault whose item <c>attachment</c>, a variable of acme's dev stage, holds a text field of that name and an attachment.</summary>
    private Vault Open(FieldType type, string value, string attachment)
    {
        var vault = _fixture.Open();
        vault.CreateEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title }, [new FieldWrite(_name, value, Protect: true, type)], ["env:acme:dev"]);
        Assert.True(vault.AddAttachment(_item, attachment, new MemoryStream(_file), out _));
        vault.Save();
        return vault;
    }
}
