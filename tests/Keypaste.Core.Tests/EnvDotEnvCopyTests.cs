using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Copy as .env gives a stage's values filled in, all or nothing, in a buffer the caller clears; an expired or unfillable
/// value refuses the whole copy, naming its item and never a value, and a protected stage is asked about first.
/// </summary>
[Trait("Level", "Integration")]
public sealed class EnvDotEnvCopyTests : IDisposable
{
    private static readonly EntryName _token = new("services", "Token");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-env-copy-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_stage_is_formatted_as_a_dotenv_with_its_placeholders_filled_in()
    {
        using var vault = NewVault();
        ProjectVariables.Set(vault, "billing", "PLAIN", "simple");
        ProjectVariables.Set(vault, "billing", "SPACED", "two words");
        vault.AddEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Username = "svc", Password = "pw" });
        Assert.True(vault.SetFields(_token, [new FieldWrite("DATABASE_URL", "postgres://{USERNAME}:{PASSWORD}@db")]));
        Assert.True(vault.AddTag(_token, "env:billing"));

        using var copy = EnvDotEnvCopy.Format(vault, "billing", "dev", new ManualClock());

        Assert.Null(copy.Refusal);
        Assert.Equal(3, copy.Count);
        Assert.Equal(
            DotEnvWriter.Header + "DATABASE_URL=postgres://svc:pw@db\nPLAIN=simple\nSPACED='two words'\n",
            new string(copy.Text!.Value));
    }

    [Fact]
    public void Disposing_the_copy_zeroes_its_text()
    {
        using var vault = NewVault();
        ProjectVariables.Set(vault, "billing", "PLAIN", "simple");

        var copy = EnvDotEnvCopy.Format(vault, "billing", "dev", new ManualClock());
        var text = copy.Text!;
        copy.Dispose();

        Assert.True(text.IsZeroed);
    }

    [Fact]
    public void An_expired_item_refuses_the_whole_copy_naming_it()
    {
        using var vault = NewVault();
        ProjectVariables.Set(vault, "billing", "PLAIN", "simple");
        vault.AddEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "pw" });
        Assert.True(vault.SetFields(_token, [new FieldWrite("API_KEY", "expired-secret")]));
        Assert.True(vault.AddTag(_token, "env:billing"));
        vault.SetExpiryUnchecked(_token, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        using var copy = EnvDotEnvCopy.Format(vault, "billing", "dev", new ManualClock(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero)));

        Assert.Null(copy.Text);
        Assert.Contains("API_KEY expired", copy.Refusal, StringComparison.Ordinal);
        Assert.Contains("services/Token", copy.Refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("expired-secret", copy.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_keypaste_cannot_fill_in_refuses_the_whole_copy()
    {
        using var vault = NewVault();
        ProjectVariables.Set(vault, "billing", "PLAIN", "simple");
        ProjectVariables.Set(vault, "billing", "LINKED", "{REF:P@I:0123}");

        using var copy = EnvDotEnvCopy.Format(vault, "billing", "dev", new ManualClock());

        Assert.Null(copy.Text);
        Assert.Contains("LINKED", copy.Refusal, StringComparison.Ordinal);
        Assert.Contains("is a reference keypaste doesn't follow", copy.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_stage_or_project_is_refused()
    {
        using var vault = NewVault();
        ProjectVariables.Set(vault, "billing", "PLAIN", "simple");

        using var noStage = EnvDotEnvCopy.Format(vault, "billing", "prod", new ManualClock());
        using var noProject = EnvDotEnvCopy.Format(vault, "shop", "dev", new ManualClock());

        Assert.Equal((EnvOutcome.NoProfile, true), (noStage.Outcome, noStage.Text is null));
        Assert.Equal((EnvOutcome.NoProject, true), (noProject.Outcome, noProject.Text is null));
    }

    [Fact]
    public void A_protected_stage_or_a_stage_holding_a_protected_item_is_asked_about_first()
    {
        using var vault = NewVault();
        ProjectVariables.Set(vault, "billing", "PLAIN", "simple");
        ProjectVariables.Set(vault, "billing", "prod", "PLAIN", "prod-value");
        ProjectVariables.Set(vault, "billing", "staging", "PLAIN", "staging-value");
        vault.AddEntry(new VaultEntry { GroupPath = _token.GroupPath, Title = _token.Title, Password = "pw" });
        Assert.True(vault.SetFields(_token, [new FieldWrite("SHARED", "s")]));
        Assert.True(vault.AddTag(_token, "env:billing:staging"));
        Assert.True(vault.AddTag(_token, "env:billing:prod"));

        Assert.False(EnvDotEnvCopy.AsksFirst(vault, "billing", "dev"));
        Assert.True(EnvDotEnvCopy.AsksFirst(vault, "billing", "prod"));
        Assert.True(EnvDotEnvCopy.AsksFirst(vault, "billing", "staging"));
    }

    private Vault NewVault() => ClaimedVault.Create(Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".kdbx"), EnvStoreTests.MasterPassword);
}
