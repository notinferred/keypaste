using System.Globalization;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;

namespace Keypaste.Core.Tests;

/// <summary>Opens, creates and restores vaults for writing under a claim taken in a home of the tests' own.</summary>
/// <remarks>
/// A claim on a file another live one already holds moves to the next home, so two opens of one file in a test meet as
/// keypaste under two homes does, never refusing each other. A claim is never released: it lasts as long as its vault,
/// and the runtime closes its lock once nothing references either. A process's homes outlive it and the next test process
/// removes them in the background, since deleting thousands of claim files at exit holds Windows' exit past the runner's limit.
/// Each vault it opens or creates carries projects' upkeep, as one the app or the command line opens does.
/// </remarks>
internal static class ClaimedVault
{
    private const int _homes = 1000;
    private const string _prefix = "keypaste-test-claims-";
    private const string _ownerFile = "owner.lock";

    // A root this young without its owner file may be a process still making it.
    private static readonly TimeSpan _settling = TimeSpan.FromMinutes(1);

    // Held for the process's life: a root whose owner file nobody holds belongs to a process that has ended.
    private static FileStream? _owner;

    private static readonly string _root = Created();

    /// <summary>A claim on <paramref name="path"/> in the first of the tests' homes where nothing holds it.</summary>
    /// <param name="path">The vault, which need not exist yet.</param>
    internal static VaultClaim Claim(string path)
    {
        var refusal = string.Empty;

        for (var home = 0; home < _homes; home++)
        {
            if (VaultClaim.TryAcquire(Path.Combine(_root, home.ToString(CultureInfo.InvariantCulture)), path, OwnerKind.CommandLine, out var claim, out refusal))
            {
                return claim;
            }
        }

        throw new InvalidOperationException(refusal);
    }

    // Each claim lasts as long as the vault it was taken for, which the caller disposes.
#pragma warning disable CA2000
    internal static Vault Create(string path, ReadOnlySpan<char> masterPassword) =>
        Create(path, masterPassword, CheapKeyDerivation.Policy);

    internal static Vault Create(string path, ReadOnlySpan<char> masterPassword, KeyDerivationPolicy keyDerivation) =>
        Attached(Vault.Create(Claim(path), path, masterPassword, keyDerivation));

    /// <summary>A new vault that reads the time from <paramref name="clock"/>.</summary>
    internal static Vault Create(string path, ReadOnlySpan<char> masterPassword, TimeProvider clock) =>
        Attached(Vault.Create(Claim(path), path, masterPassword, CheapKeyDerivation.Policy, clock));

    internal static Vault CreateWith(string path, ReadOnlySpan<char> masterPassword, string? keyfilePath, HardwareKey? hardwareKey = null) =>
        Attached(Vault.CreateWith(Claim(path), path, masterPassword, CheapKeyDerivation.Policy, keyfilePath, hardwareKey));

    internal static Vault Open(string path, ReadOnlySpan<char> masterPassword) =>
        Attached(Vault.Open(Claim(path), path, masterPassword));

    /// <summary>The vault at <paramref name="path"/>, reading the time from <paramref name="clock"/> from the open on.</summary>
    internal static Vault Open(string path, ReadOnlySpan<char> masterPassword, TimeProvider clock) =>
        Attached(Vault.Open(Claim(path), path, masterPassword, clock));

    internal static Vault Open(string path, ReadOnlySpan<char> masterPassword, string? keyfilePath) =>
        Attached(Vault.Open(Claim(path), path, masterPassword, keyfilePath));

    internal static Vault Open(string path, ReadOnlySpan<char> masterPassword, string? keyfilePath, HardwareKey? hardwareKey) =>
        Attached(Vault.Open(Claim(path), path, masterPassword, keyfilePath, hardwareKey));

    internal static Vault Open(string path, VaultKeyParts parts, HardwareKey? hardwareKey) =>
        Attached(Vault.Open(Claim(path), path, parts, hardwareKey));

    private static Vault Attached(Vault vault)
    {
        ProjectUpkeep.Attach(vault);
        return vault;
    }

    internal static VaultCreationOutcome TryCreate(
        string path, ReadOnlySpan<char> password, ReadOnlySpan<char> confirmation, out Vault? created, out string failure) =>
        VaultCreation.TryCreate(Claim(path), path, password, confirmation, keyfilePath: null, hardwareKey: null, CheapKeyDerivation.Policy, out created, out failure);

    internal static VaultCreationOutcome TryCreate(
        string path, ReadOnlySpan<char> password, ReadOnlySpan<char> confirmation, string? keyfilePath, out Vault? created, out string failure) =>
        VaultCreation.TryCreate(Claim(path), path, password, confirmation, keyfilePath, hardwareKey: null, CheapKeyDerivation.Policy, out created, out failure);

    internal static VaultCreationOutcome TryCreate(
        string path,
        ReadOnlySpan<char> password,
        ReadOnlySpan<char> confirmation,
        string? keyfilePath,
        HardwareKey? hardwareKey,
        out Vault? created,
        out string failure) =>
        VaultCreation.TryCreate(Claim(path), path, password, confirmation, keyfilePath, hardwareKey, CheapKeyDerivation.Policy, out created, out failure);
#pragma warning restore CA2000

    internal static VaultRestoreReport Restore(VaultBackupSummary validated) =>
        Restore(validated, beforeReplacing: null, waitBetweenAttempts: null);

    internal static VaultRestoreReport Restore(
        VaultBackupSummary validated, Action<string>? beforeReplacing, Action<int>? waitBetweenAttempts, Action? beforeLastLook = null, Action? afterReplacing = null)
    {
        using var claim = Claim(validated.VaultPath);
        return VaultBackups.Restore(claim, validated, beforeReplacing, waitBetweenAttempts, beforeLastLook: beforeLastLook, afterReplacing: afterReplacing);
    }

    private static string Created()
    {
        // Beside the temporary folder this process started with, never inside the one a save redirects it to, which is deleted at exit.
        var parent = ProcessTemporaryDirectory.OriginalTemporaryVariables.TryGetValue("TMP", out var original) && !string.IsNullOrEmpty(original)
            ? original
            : Path.GetTempPath();
        var root = Directory.CreateDirectory(Path.Combine(parent, _prefix + Guid.NewGuid().ToString("N"))).FullName;
        _owner = new FileStream(Path.Combine(root, _ownerFile), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        new Thread(() => RemoveEnded(parent, root)) { IsBackground = true, Name = "ended claim homes" }.Start();
        return root;
    }

    private static void RemoveEnded(string parent, string own)
    {
        string[] roots;
        try
        {
            roots = Directory.GetDirectories(parent, _prefix + "*");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var root in roots.Where(root => !string.Equals(root, own, StringComparison.Ordinal)))
        {
            try
            {
                if (Ended(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Another process's, still in use, or removed meanwhile: the next test process tries again.
            }
        }
    }

    private static bool Ended(string root)
    {
        var owner = Path.Combine(root, _ownerFile);
        if (!File.Exists(owner))
        {
            return DateTime.UtcNow - Directory.GetCreationTimeUtc(root) > _settling;
        }

        try
        {
            using var _ = new FileStream(owner, FileMode.Open, FileAccess.Write, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
