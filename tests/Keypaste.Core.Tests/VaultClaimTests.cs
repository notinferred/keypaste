using System.Globalization;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>One owner per vault: a second claim is refused and names the first.</summary>
[Trait("Level", "Integration")]
public sealed class VaultClaimTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-claim-tests-").FullName;

    private string Vault(string name = "vault.kdbx") => Path.Combine(_home, name);

    [Fact]
    public void ASecondClaimOnTheSameVault_IsRefusedAndNamesTheHolder()
    {
        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out var first, out _));

        using (first)
        {
            Assert.False(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.TerminalAgent, out var second, out var refusal));

            Assert.Null(second);
            second?.Dispose();
            Assert.Contains(
                string.Create(CultureInfo.InvariantCulture, $"the keypaste desktop app (process {Environment.ProcessId})"),
                refusal,
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// <c>keypaste approve</c> names itself on disk by the kind every keypaste reads, and a
    /// refusal names it by its command.
    /// </summary>
    [Fact]
    public void KeypasteApproveHoldingTheVault_KeepsItsKindOnDisk_AndIsNamedByItsCommand()
    {
        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.TerminalAgent, out var first, out _));

        using (first)
        {
            Assert.Contains("kind=TerminalAgent", File.ReadAllLines(Path.Combine(_home, VaultClaim.DirectoryName, first.Vault.Key + ".owner")));
            Assert.False(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out _, out var refusal, out var holder));
            Assert.Contains("keypaste approve (process", refusal, StringComparison.Ordinal);
            Assert.Equal(new VaultOwner(OwnerKind.TerminalAgent, Environment.ProcessId, first.Vault.Path), holder);
        }
    }

    [Fact]
    public void AClaimTaken_NamesNoHolder()
    {
        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out var claim, out _, out var holder));

        Assert.Null(holder);
        claim.Dispose();
    }

    [Fact]
    public void AReleasedClaim_CanBeTakenAgain()
    {
        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out var first, out _));
        first.Dispose();

        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.TerminalAgent, out var second, out _));
        second.Dispose();
    }

    [Fact]
    public void AReleasedClaim_IsNoLongerHeld()
    {
        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.CommandLine, out var claim, out _));
        Assert.True(claim.IsHeld);

        claim.Dispose();

        Assert.False(claim.IsHeld);
    }

    [Fact]
    public void TwoSpellingsOfOneVault_MeetAtOneClaim()
    {
        var respelled = Path.Combine(_home, ".", OperatingSystem.IsLinux() ? "vault.kdbx" : "VAULT.KDBX");

        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out var first, out _));

        using (first)
        {
            Assert.False(VaultClaim.TryAcquire(_home, respelled, OwnerKind.TerminalAgent, out _, out _));
        }
    }

    [Fact]
    public void TwoVaults_DoNotContend()
    {
        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out var first, out _));
        Assert.True(VaultClaim.TryAcquire(_home, Vault("other.kdbx"), OwnerKind.DesktopApp, out var second, out _));

        first.Dispose();
        second.Dispose();
    }

    [Fact]
    public void HolderOf_names_who_holds_a_vault_and_takes_nothing()
    {
        Assert.Null(VaultClaim.HolderOf(_home, Vault()));
        Assert.False(Directory.Exists(Path.Combine(_home, VaultClaim.DirectoryName)));

        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.TerminalAgent, out var held, out _));

        using (held)
        {
            Assert.Equal(new VaultOwner(OwnerKind.TerminalAgent, Environment.ProcessId, held.Vault.Path), VaultClaim.HolderOf(_home, Vault()));
            Assert.Null(VaultClaim.HolderOf(_home, Vault("other.kdbx")));
            Assert.False(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out _, out _));
        }

        Assert.Null(VaultClaim.HolderOf(_home, Vault()));
        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out var next, out _));
        next.Dispose();
    }

    /// <summary>
    /// The holders a home's claims name are the vaults held now: a released claim leaves its empty <c>.lock</c> behind, which
    /// names nobody and keeps no later claim out.
    /// </summary>
    [Fact]
    public void Holders_names_each_vault_held_now_and_none_a_released_claim_left_its_lock_for()
    {
        Assert.Empty(VaultClaim.Holders(_home));

        Assert.True(VaultClaim.TryAcquire(_home, Vault("a.kdbx"), OwnerKind.DesktopApp, out var a, out _));
        Assert.True(VaultClaim.TryAcquire(_home, Vault("b.kdbx"), OwnerKind.TerminalAgent, out var b, out _));

        using (a)
        {
            using (b)
            {
                Assert.Equal(
                    new[] { a.Owner, b.Owner }.OrderBy(owner => VaultIdentityKey(owner.VaultPath), StringComparer.Ordinal),
                    VaultClaim.Holders(_home));
            }

            Assert.Equal([a.Owner], VaultClaim.Holders(_home));
        }

        Assert.Empty(VaultClaim.Holders(_home));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_home, VaultClaim.DirectoryName), "*.lock").Length);
        Assert.True(VaultClaim.TryAcquire(_home, Vault("b.kdbx"), OwnerKind.DesktopApp, out var again, out _));
        again.Dispose();
    }

    private string VaultIdentityKey(string path) => VaultIdentity.Of(_home, path).Key;

    [Fact]
    public void AClaimNeedsNoVaultYet_SoCreatingOneIsCoveredToo()
    {
        Assert.False(File.Exists(Vault("new.kdbx")));
        Assert.True(VaultClaim.TryAcquire(_home, Vault("new.kdbx"), OwnerKind.DesktopApp, out var claim, out _));

        Assert.Equal(PathIdentity.Canonical(Vault("new.kdbx")), claim.Vault.Path);
        claim.Dispose();
    }

    public void Dispose() => Directory.Delete(_home, recursive: true);
}
