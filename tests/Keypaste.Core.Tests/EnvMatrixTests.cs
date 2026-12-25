using System.Reflection;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A project's keys against its profiles, compared by value and holding none.</summary>
[Trait("Level", "Integration")]
public sealed class EnvMatrixTests : IDisposable
{
    internal const string Shared = "shared-value-sentinel";

    /// <summary>The entry of its own holding staging's JWT_SIGNING_KEY, so its expiry spares staging's other keys.</summary>
    internal static readonly EntryName Signing = new("services", "Signing");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-env-matrix-").FullName;
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 9, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly Vault _vault;

    public EnvMatrixTests() => _vault = Seeded(_directory);

    /// <summary>
    /// <c>acme-api</c> with dev, staging and prod: SENTRY_DSN only in prod, STRIPE_KEY the same in dev
    /// and prod, and staging's JWT_SIGNING_KEY on <see cref="Signing"/>, which expired on 2026-09-01.
    /// </summary>
    internal static Vault Seeded(string directory)
    {
        var vault = ClaimedVault.Create(Path.Combine(directory, "vault.kdbx"), EnvStoreTests.MasterPassword);

        ProjectVariables.Set(vault, "acme-api", "DATABASE_URL", "dev-db");
        ProjectVariables.Set(vault, "acme-api", "STRIPE_KEY", Shared);
        ProjectVariables.Set(vault, "acme-api", "prod", "DATABASE_URL", "prod-db");
        ProjectVariables.Set(vault, "acme-api", "prod", "STRIPE_KEY", Shared);
        ProjectVariables.Set(vault, "acme-api", "prod", "SENTRY_DSN", "prod-sentry");
        ProjectVariables.Set(vault, "acme-api", "staging", "DATABASE_URL", "staging-db");
        vault.AddEntry(new VaultEntry { GroupPath = Signing.GroupPath, Title = Signing.Title });
        vault.SetFields(Signing, [new FieldWrite("JWT_SIGNING_KEY", "staging-jwt")]);
        vault.AddTag(Signing, "env:acme-api:staging");
        vault.SetExpiryUnchecked(Signing, new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero));

        return vault;
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void States_SetMissingUnusable()
    {
        var matrix = EnvMatrix.Build(_vault, "acme-api", _clock);

        Assert.Equal(["DATABASE_URL", "JWT_SIGNING_KEY", "SENTRY_DSN", "STRIPE_KEY"], matrix.Rows.Select(row => row.Key));

        var sentry = matrix.Row("SENTRY_DSN")!;
        Assert.Equal([EnvCellState.Missing, EnvCellState.Missing, EnvCellState.Set], sentry.Cells.Select(cell => cell.State));

        var jwt = matrix.Row("JWT_SIGNING_KEY")!.Cells[1];
        Assert.Equal(EnvCellState.Unusable, jwt.State);
        Assert.Equal("staging", jwt.Profile);
        Assert.Equal("expired 2026-09-01 00:00:00Z (services/Signing)", jwt.Problem);
        Assert.Equal(EnvProblemKind.Expired, Assert.Single(jwt.Problems).Kind);
        Assert.Equal([Signing], jwt.Sources);

        Assert.Null(matrix.Row("ABSENT"));
        Assert.Empty(EnvMatrix.Build(_vault, "absent", _clock).Rows);
    }

    [Fact]
    public void SameValueAcrossProfiles_IsFlagged()
    {
        var matrix = EnvMatrix.Build(_vault, "acme-api", _clock);

        var stripe = matrix.Row("STRIPE_KEY")!;
        Assert.Equal(["prod"], stripe.Cells[0].SameValueAs);
        Assert.Equal(["dev"], stripe.Cells[2].SameValueAs);
        Assert.All(matrix.Row("DATABASE_URL")!.Cells, cell => Assert.Empty(cell.SameValueAs));
    }

    [Fact]
    public void Values_AreComparedAsTheyLeave_WithTheirPlaceholdersFilledIn()
    {
        ProjectVariables.Set(_vault, "acme-api", "API_HOST", "api.example");
        ProjectVariables.Set(_vault, "acme-api", "API_URL", "https://{S:API_HOST}");
        ProjectVariables.Set(_vault, "acme-api", "staging", "API_URL", "https://api.example");
        ProjectVariables.Set(_vault, "acme-api", "prod", "API_URL", "https://{S:API_HOST}");

        var matrix = EnvMatrix.Build(_vault, "acme-api", _clock);
        var api = matrix.Row("API_URL")!;

        Assert.Equal(["staging"], api.Cells[0].SameValueAs);
        Assert.Equal(["dev"], api.Cells[1].SameValueAs);
        Assert.Equal(EnvCellState.Unusable, api.Cells[2].State);
        Assert.Equal("holds the KeePass placeholder {S:…}, which names no field of its item (env/acme-api/variables prod)", api.Cells[2].Problem);
        Assert.Equal(EnvProblemKind.Placeholder, Assert.Single(api.Cells[2].Problems).Kind);
        Assert.Contains(new EnvDiffLine("API_URL", EnvDiffKind.SameValue, "dev", "staging"), EnvDiff.Compare(matrix, "dev", "staging"));
    }

    [Fact]
    public void ProfilesAndValues_ComeFromOneReadOfTheVault()
    {
        var read = _vault.ReadEnvSnapshot();
        ProjectVariables.Set(_vault, "acme-api", "qa", "DATABASE_URL", "qa-db");
        ProjectVariables.Set(_vault, "acme-api", "DATABASE_URL", "prod-db");

        var matrix = EnvMatrix.Build(read, "acme-api", _clock.GetUtcNow());

        Assert.Equal(["dev", "staging", "prod"], matrix.Profiles.Select(profile => profile.Name));
        Assert.Empty(matrix.Row("DATABASE_URL")!.Cells[0].SameValueAs);

        var now = EnvMatrix.Build(_vault, "acme-api", _clock);
        Assert.Contains("qa", now.Profiles.Select(profile => profile.Name));
        Assert.Equal(["prod"], now.Row("DATABASE_URL")!.Cells[0].SameValueAs);
    }

    [Fact]
    public void NoRecordHasAValueMember()
    {
        foreach (var type in new[] { typeof(EnvMatrix), typeof(EnvMatrixRow), typeof(EnvCell), typeof(EnvProfileInfo), typeof(EnvDiffLine) })
        {
            var members = type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Select(property => property.Name)
                .Concat(type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Select(field => field.Name));

            foreach (var member in members)
            {
                Assert.DoesNotMatch("(?i)(^|[<_])(value|values|password|secret)(>|$)", member);
            }
        }

        var matrix = EnvMatrix.Build(_vault, "acme-api", _clock);
        Assert.DoesNotContain(Shared, string.Concat(matrix.Rows.SelectMany(row => row.Cells).Select(cell => cell + string.Join(",", cell.SameValueAs))), StringComparison.Ordinal);
    }

    [Fact]
    public void ProfileOrder()
    {
        var matrix = EnvMatrix.Build(_vault, "acme-api", _clock);

        Assert.Equal(["dev", "staging", "prod"], matrix.Profiles.Select(profile => profile.Name));
        Assert.All(matrix.Rows, row => Assert.Equal(["dev", "staging", "prod"], row.Cells.Select(cell => cell.Profile)));
    }
}
