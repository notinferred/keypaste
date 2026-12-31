using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Which items are a certificate's, told from what they hold; the file keeps nothing about it.</summary>
[Trait("Level", "Integration")]
public sealed class CertificateItemTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private static readonly DateTimeOffset _expires = new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-certificate-item-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(ItemKind.None, "", "", true)]
    [InlineData(ItemKind.SecureNote, "", "", true)]
    [InlineData(ItemKind.SecureNote, "Renewed by hand.", "", false)]
    [InlineData(ItemKind.None, "", "pfx-pass", false)]
    [InlineData(ItemKind.Server, "", "", false)]
    [InlineData(ItemKind.Login, "", "", false)]
    public void An_item_is_a_certificates_only_when_it_is_nothing_else(ItemKind kind, string notes, string password, bool isCertificate)
    {
        var name = new EntryName(string.Empty, "tls");
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);
        vault.AddEntry(new VaultEntry { Title = "tls", Kind = kind, Notes = notes, Password = password });
        Assert.True(vault.SetFields(name, [new FieldWrite("Certificate", Certificate(_expires), Type: FieldType.Certificate)]));

        Assert.Equal(isCertificate, vault.ReadCertificateItem(name) is not null);
        Assert.Equal(isCertificate ? [vault.Find(name)!.Uuid!] : [], vault.ReadCertificateItems().Keys);
        Assert.Equal(kind, vault.Find(name)!.Kind);
    }

    [Theory]
    [InlineData("API key", FieldType.Secret, "sk-live-1", false)]
    [InlineData("Backup code", FieldType.OneTimeCode, "GEZDGNBVGY3TQOJQ", false)]
    [InlineData("API key", FieldType.Secret, "", true)]
    [InlineData("Private key", FieldType.PrivateKey, "-----BEGIN PRIVATE KEY-----", true)]
    [InlineData("Host", FieldType.Text, "api.acme.dev", true)]
    public void A_filled_secret_or_a_one_time_code_beside_it_makes_the_item_more_than_a_certificate(string field, FieldType type, string value, bool isCertificate)
    {
        var name = new EntryName(string.Empty, "tls");
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);
        vault.AddEntry(new VaultEntry { Title = "tls" });
        Assert.True(vault.SetFields(name, [new FieldWrite("Certificate", Certificate(_expires), Type: FieldType.Certificate), new FieldWrite(field, value, Type: type)]));

        Assert.Equal(isCertificate, vault.ReadCertificateItem(name) is not null);
        Assert.Equal(isCertificate ? 1 : 0, vault.ReadCertificateItems().Count);
    }

    [Fact]
    public void A_field_that_was_a_reference_and_now_holds_a_certificate_makes_the_item_its_own()
    {
        var name = new EntryName(string.Empty, "tls");
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);
        vault.AddEntry(new VaultEntry { Title = "tls" });
        Assert.True(vault.SetFields(name, [new FieldWrite("Certificate", Certificate(_expires), Type: FieldType.Reference)]));

        Assert.NotNull(vault.ReadCertificateItem(name));
        Assert.Single(vault.ReadCertificateItems());
    }

    [Fact]
    public void An_items_own_one_time_code_makes_it_more_than_a_certificate()
    {
        var name = new EntryName(string.Empty, "tls");
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);
        vault.AddEntry(new VaultEntry { Title = "tls" });
        Assert.True(vault.SetFields(name, [new FieldWrite("Certificate", Certificate(_expires), Type: FieldType.Certificate)]));
        Assert.True(vault.SetTotp(name, "GEZDGNBVGY3TQOJQ"));

        Assert.Null(vault.ReadCertificateItem(name));
        Assert.Empty(vault.ReadCertificateItems());
    }

    [Fact]
    public void The_first_to_expire_speaks_for_the_item_and_a_deleted_one_is_left_out()
    {
        var name = new EntryName(string.Empty, "tls");
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);
        vault.AddEntry(new VaultEntry { Title = "tls" });
        Assert.True(vault.SetFields(name,
        [
            new FieldWrite("Root", Certificate(_expires.AddYears(5)), Type: FieldType.Certificate),
            new FieldWrite("Leaf", Certificate(_expires), Type: FieldType.Certificate),
            new FieldWrite("Unreadable", "not a certificate", Type: FieldType.Certificate),
        ]));

        Assert.Equal(("Leaf", _expires), (vault.ReadCertificateItem(name)!.Field, vault.ReadCertificateItem(name)!.Facts.Expires));
        Assert.Equal(_expires, Assert.Single(vault.ReadCertificateItems()).Value.Expires);

        _ = vault.RemoveEntry(name, out _);
        Assert.Empty(vault.ReadCertificateItems());
    }

    private static string Certificate(DateTimeOffset expires) => FieldFactsTests.DemoCertificate("api.acme.dev", expires, "api.acme.dev");
}
