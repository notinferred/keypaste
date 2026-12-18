using Keypaste.Core;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// Copy as .env, a secret path: a project's variables leave keypaste together as one <c>.env</c> text, secrets included, through the
/// clipboard that clears itself and counted as a use, with what no <c>.env</c> holds left out and an empty variable written empty.
/// </summary>
[Trait("Level", "Integration")]
public sealed class CopyAsDotEnvTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _secret = "SENTINEL-DOTENV-SECRET-5d1e";

    private static readonly EntryName _variables = new(string.Empty, ".env.newsletter");
    private static readonly EntryName _login = new(string.Empty, "github.com");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-copy-dotenv-").FullName;
    private readonly string _vaultPath;

    public CopyAsDotEnvTests()
    {
        _vaultPath = Path.Combine(_directory, "vault.kdbx");
        KeePassInterop.WriteForeignUnchecked(_vaultPath, System.Text.Encoding.UTF8.GetBytes(_master), null, "AES-KDF", "AES-256");

        using var vault = ClaimedVault.Open(_vaultPath, _master);
        vault.AddEntry(new VaultEntry { Title = _variables.Title });
        vault.SetFields(_variables,
        [
            new FieldWrite("RESEND_API_KEY", _secret, Type: FieldType.Secret),
            new FieldWrite("NEWSLETTER_FROM", "news@acme.dev", Protect: false, Type: FieldType.Text),
            new FieldWrite("NEWSLETTER_LIST_ID", string.Empty, Protect: false, Type: FieldType.Text),
            new FieldWrite("TOTP_SEED", "JBSWY3DPEHPK3PXP", Type: FieldType.OneTimeCode),
        ]);
        vault.AddTag(_variables, "env:newsletter:dev");
        vault.AddEntry(new VaultEntry { Title = _login.Title, Username = "sam", Password = "Kq1-v9!Qe7#Lw2@Rz5" });
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task A_projects_variables_copy_as_one_dotenv_through_the_clearing_clipboard()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_variables);
        var uses = Uses(context);

        Assert.True(detail.OffersCopyAsDotEnv);
        await detail.CopyAsDotEnvCommand.ExecuteAsync(null);

        var copied = context.Clipboard.Content!;
        Assert.StartsWith(DotEnvWriter.Header, copied, StringComparison.Ordinal);
        var lines = copied[DotEnvWriter.Header.Length..].Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["RESEND_API_KEY", "NEWSLETTER_FROM", "NEWSLETTER_LIST_ID"], lines.Select(line => line.Split('=')[0]));
        Assert.Contains(_secret, copied, StringComparison.Ordinal);
        Assert.Contains("NEWSLETTER_LIST_ID=", lines);
        Assert.DoesNotContain("TOTP_SEED", copied, StringComparison.Ordinal);
        Assert.DoesNotContain("JBSWY3DPEHPK3PXP", copied, StringComparison.Ordinal);
        Assert.True(context.Countdown.IsCounting, "the copied secrets stay on the clipboard with no countdown");
        Assert.Equal(uses + 1, Uses(context));
        Assert.Null(context.Entries.Error);
    }

    [Fact]
    public void Only_a_projects_variables_offer_copy_as_dotenv()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);

        Assert.False(context.Open(_login).OffersCopyAsDotEnv);
    }

    // How often the person used the item, by its UUID, as Recent reads it.
    private static ulong Uses(UnlockedScreens context) =>
        context.Vault.ReadUses().TryGetValue(context.Vault.EntryUuid(_variables)!, out var use) ? use.Count : 0;
}
