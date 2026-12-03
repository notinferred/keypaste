using Keypaste.Core;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>The built keypaste creates a vault at the production key-derivation cost, which every workspace's copy skips.</summary>
[Trait("Level", "Process")]
public sealed class InitTests
{
    [Fact]
    public void Keypaste_init_writes_a_vault_whose_header_states_the_production_key_derivation_cost()
    {
        using var workspace = new Workspace();
        var created = Path.Combine(Path.GetDirectoryName(workspace.Vault)!, "init.kdbx");

        workspace.Keypaste("init", Workspace.Master, Workspace.Master, created);

        Assert.Equal(
            new VaultKeyDerivation(KeyDerivationFunction.Argon2d, KdbxFormat.Argon2Iterations, KdbxFormat.Argon2Memory, KdbxFormat.Argon2Parallelism),
            VaultKeyDerivation.Read(created));
    }
}
