using System.Text;
using KeePassLib;
using KeePassLib.Cryptography.KeyDerivation;
using KeePassLib.Keys;
using KeePassLib.Serialization;
using Keypaste.Core.Clients;
using Keypaste.Core.Health;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The key-derivation cost a vault is created with: <see cref="KdbxFormat"/>'s through every public way to create one, and
/// a token one only where a test passes <see cref="CheapKeyDerivation.Policy"/>.
/// </summary>
[Trait("Level", "Integration")]
[Trait("Needs", "CultureFree")]
public sealed class KeyDerivationCostTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-kdf-cost-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_vault_created_through_the_public_api_derives_its_key_at_the_stated_production_cost()
    {
        // The public overload, which names no policy; its claim lasts as long as the vault, as ClaimedVault's do.
#pragma warning disable CA2000
        var parameters = CreatedWith(path => Vault.Create(ClaimedVault.Claim(path), path, _master));
#pragma warning restore CA2000

        Assert.Equal(new Argon2Kdf(Argon2Type.D).Uuid, parameters.KdfUuid);
        Assert.Equal(KdbxFormat.Argon2Iterations, parameters.GetUInt64(Argon2Kdf.ParamIterations, 0));
        Assert.Equal(KdbxFormat.Argon2Memory, parameters.GetUInt64(Argon2Kdf.ParamMemory, 0));
        Assert.Equal(KdbxFormat.Argon2Parallelism, parameters.GetUInt32(Argon2Kdf.ParamParallelism, 0));
        Assert.Equal(KdbxFormat.Argon2Version, parameters.GetUInt32(Argon2Kdf.ParamVersion, 0));
        Assert.Equal(64UL * 1024 * 1024, KdbxFormat.Argon2Memory);
        Assert.Equal(2UL, KdbxFormat.Argon2Iterations);
        Assert.Equal(2U, KdbxFormat.Argon2Parallelism);
    }

    [Fact]
    public void A_vault_a_test_creates_derives_its_key_at_the_token_cost_with_the_same_algorithm()
    {
        var parameters = CreatedWith(path => ClaimedVault.Create(path, _master));

        Assert.Equal(new Argon2Kdf(Argon2Type.D).Uuid, parameters.KdfUuid);
        Assert.Equal(CheapKeyDerivation.Iterations, parameters.GetUInt64(Argon2Kdf.ParamIterations, 0));
        Assert.Equal(CheapKeyDerivation.Memory, parameters.GetUInt64(Argon2Kdf.ParamMemory, 0));
        Assert.Equal(KdbxFormat.Argon2Parallelism, parameters.GetUInt32(Argon2Kdf.ParamParallelism, 0));
    }

    /// <summary>A health check, a strengthen and a creation nobody gave a policy compare against and write the production cost.</summary>
    [Fact]
    public void Every_public_default_is_the_production_policy()
    {
        var production = new VaultKeyDerivation(KeyDerivationFunction.Argon2d, KdbxFormat.Argon2Iterations, KdbxFormat.Argon2Memory, KdbxFormat.Argon2Parallelism);

        Assert.Equal(production, KeyDerivationPolicy.Production.Standard);
        Assert.Equal(production, VaultKeyDerivation.Keypastes);
        Assert.Same(KeyDerivationPolicy.Production, new HealthScope(McpClientMachine.From(_ => null, McpClientMachine.CurrentPlatform), _ => null, null, null, null).KeyDerivation);
        Assert.True(CheapKeyDerivation.Policy.Standard.IsWeakerThanKeypastes);
    }

    private KdfParameters CreatedWith(Func<string, Vault> create)
    {
        var path = Path.Combine(_directory, Path.GetRandomFileName() + ".kdbx");
        using (var vault = create(path))
        {
            vault.Save();
        }

        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(_master), false));
        PwDatabase database = new();
        try
        {
            database.Open(IOConnectionInfo.FromPath(path), key, null);
            return database.KdfParameters;
        }
        finally
        {
            database.Close();
        }
    }
}
