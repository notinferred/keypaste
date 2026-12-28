using System.Globalization;
using Keypaste.Core.Home;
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
            Assert.False(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.CommandLine, out var second, out var refusal));

            Assert.Null(second);
            second?.Dispose();
            Assert.Contains(
                string.Create(CultureInfo.InvariantCulture, $"the keypaste desktop app (process {Environment.ProcessId})"),
                refusal,
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A keypaste command names itself on disk by the kind every keypaste reads, and a refusal names it by what it is.
    /// </summary>
    [Fact]
    public void AKeypasteCommandHoldingTheVault_KeepsItsKindOnDisk_AndIsNamedByWhatItIs()
    {
        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.CommandLine, out var first, out _));

        using (first)
        {
            Assert.Contains("kind=CommandLine", File.ReadAllLines(Path.Combine(_home, VaultClaim.DirectoryName, first.Vault.Key + ".owner")));
            Assert.False(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out _, out var refusal, out var holder));
            Assert.Contains("a keypaste command (process", refusal, StringComparison.Ordinal);
            Assert.Equal(new VaultOwner(OwnerKind.CommandLine, Environment.ProcessId, first.Vault.Path), holder);
        }
    }

    /// <summary>Only a claim held now by something other than a keypaste command says the app may have the vault open; the look leaves the claim free to take.</summary>
    [Fact]
    public void The_app_may_hold_a_vault_only_while_its_claim_is_held()
    {
        Assert.False(VaultClaim.AppMayHold(_home, Vault()));

        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out var app, out _));
        var name = Path.Combine(_home, VaultClaim.DirectoryName, app.Vault.Key + ".owner");
        var left = File.ReadAllText(name);
        Assert.True(VaultClaim.AppMayHold(_home, Vault()));
        Assert.False(VaultClaim.AppMayHold(_home, Vault("other.kdbx")));
        app.Dispose();
        Assert.False(VaultClaim.AppMayHold(_home, Vault()));

        File.WriteAllText(name, left);
        Assert.False(VaultClaim.AppMayHold(_home, Vault()));

        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.CommandLine, out var command, out _));
        Assert.False(VaultClaim.AppMayHold(_home, Vault()));
        command.Dispose();
    }

    /// <summary>Other programs' locks can hide a held one from every read of Linux's lock list, so the holder is found without it.</summary>
    [Fact]
    public void A_vaults_claim_is_found_held_though_every_read_of_Linuxs_lock_list_misses_it()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "only Linux reads the claim from /proc/locks");

        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out var app, out _));
        var claim = Path.Combine(_home, VaultClaim.DirectoryName, app.Vault.Key + ".lock");

        using (app)
        {
            Assert.Equal(ClaimState.Held, ClaimLook.Look(claim, () => []));
        }

        Assert.Equal(ClaimState.Free, ClaimLook.Look(claim));
    }

    /// <summary>An app that holds the vault and is locked on it or still unlocking it listens for it, so a request waits there instead of being told it can't reach the app.</summary>
    [Fact]
    public async Task An_app_holding_a_vault_is_out_of_reach_only_while_it_takes_connections_nowhere_for_it()
    {
        Assert.False(await OutOfReachAsync());

        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out var held, out _));

        using (held)
        {
            Assert.True(await OutOfReachAsync());

            using (OperatingSystem.IsWindows() ? null : new LeftSocket(LockedAppEndpoint.NameFor(held.Vault)))
            {
                Assert.True(await OutOfReachAsync());
            }

            using (LockedAppEndpoint.Listen(LockedAppEndpoint.NameFor(held.Vault), held.Vault, new WaitingToUnlock(TimeProvider.System), _ => { }, _ => { }, TimeProvider.System, () => false))
            {
                Assert.False(await OutOfReachAsync());
            }
        }

        async Task<bool> OutOfReachAsync()
        {
            var (client, outOfReach) = await VaultConnection.ConnectAsync("keypaste-tests-" + Guid.NewGuid().ToString("n"), _home, Vault(), TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
            Assert.Null(client);
            return outOfReach;
        }
    }

    /// <summary>
    /// The claim 1.0.0's <c>keypaste approve</c> wrote names a kind this keypaste no longer has: it names nobody, so nothing
    /// routes to it, and the lock it holds still keeps every other claim out.
    /// </summary>
    [Fact]
    public void A_claim_naming_the_removed_keypaste_approve_names_nobody()
    {
        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.CommandLine, out var held, out _));

        using (held)
        {
            var owner = Path.Combine(_home, VaultClaim.DirectoryName, held.Vault.Key + ".owner");
            File.WriteAllText(owner, $"kind=TerminalAgent\npid={Environment.ProcessId}\nvault={held.Vault.Path}\n");

            Assert.Null(VaultClaim.HolderOf(_home, Vault()));
            Assert.False(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out _, out var refusal));
            Assert.Contains(VaultOwner.Unknown, refusal, StringComparison.Ordinal);
        }
    }

    /// <summary>A disk too full to take a claim on is said to be full, whichever of the claim's files it refuses, and never to be another keypaste.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_full_disk_is_not_another_keypaste(bool atTheLock)
    {
        // The lock file of an earlier unlock is there, as it is for any vault opened before.
        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out var earlier, out _));
        earlier.Dispose();

        static IOException Full() => new("No space left on device : '/a/path'", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);

        Assert.False(VaultClaim.TryAcquire(
            _home,
            Vault(),
            OwnerKind.DesktopApp,
            atTheLock ? _ => throw Full() : ClaimHold.Take,
            atTheLock ? HomeFiles.Create : _ => throw Full(),
            out _,
            out var refusal,
            out var holder));

        Assert.Null(holder);
        Assert.Equal("the disk with keypaste's folder is full, so keypaste couldn't open the vault. Nothing was changed. Free some space, then try again.", refusal);

        // With space back, the claim is free to take.
        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out var again, out _));
        again.Dispose();
    }

    /// <summary>Any other error at the lock is told as itself, though the lock file is there.</summary>
    [Fact]
    public void An_error_at_the_lock_is_not_another_keypaste()
    {
        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.DesktopApp, out var earlier, out _));
        earlier.Dispose();

        Assert.False(VaultClaim.TryAcquire(
            _home, Vault(), OwnerKind.DesktopApp, _ => throw new IOException("Input/output error", 5), HomeFiles.Create, out _, out var refusal, out var holder));

        Assert.Null(holder);
        Assert.DoesNotContain("already unlocked", refusal, StringComparison.Ordinal);
        Assert.Contains("could not record", refusal, StringComparison.Ordinal);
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

        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.CommandLine, out var second, out _));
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
            Assert.False(VaultClaim.TryAcquire(_home, respelled, OwnerKind.CommandLine, out _, out _));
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

        Assert.True(VaultClaim.TryAcquire(_home, Vault(), OwnerKind.CommandLine, out var held, out _));

        using (held)
        {
            Assert.Equal(new VaultOwner(OwnerKind.CommandLine, Environment.ProcessId, held.Vault.Path), VaultClaim.HolderOf(_home, Vault()));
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
        Assert.True(VaultClaim.TryAcquire(_home, Vault("b.kdbx"), OwnerKind.CommandLine, out var b, out _));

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
