using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Keypaste.Core.Home;
using Keypaste.Core.Internal;

namespace Keypaste.Core.Ownership;

/// <summary>
/// One process's exclusive hold on a vault, taken before the vault is opened and kept while it is
/// unlocked.
/// </summary>
/// <remarks>
/// <para>
/// The open <c>.lock</c> handle is the claim, as with the audit log's sidecar: the operating system
/// closes it when the holder dies, so a crash leaves nothing to clean up. The <c>.owner</c> file
/// beside it only names the holder for a refusal and is never trusted to decide anything.
/// </para>
/// <para>
/// Claims live under keypaste's home, so a process given a different <c>KEYPASTE_HOME</c> is a
/// separate installation that does not see them (THREATS.md T-29).
/// </para>
/// </remarks>
public sealed class VaultClaim : IDisposable
{
    /// <summary>The directory under keypaste's home that holds claims.</summary>
    public const string DirectoryName = "sessions";

    private readonly ClaimHold _lock;
    private readonly string _ownerPath;
    private volatile bool _disposed;

    private VaultClaim(ClaimHold held, string ownerPath, string home, VaultIdentity vault, VaultOwner owner)
    {
        _lock = held;
        _ownerPath = ownerPath;
        Home = home;
        Vault = vault;
        Owner = owner;
    }

    /// <summary>keypaste's home the claim was taken in.</summary>
    internal string Home { get; }

    /// <summary>The vault this claim holds.</summary>
    public VaultIdentity Vault { get; }

    /// <summary>Whether a path names the vault this claim holds.</summary>
    /// <param name="vaultPath">The path another process named.</param>
    /// <returns><see langword="true"/> when both canonicalise to one file.</returns>
    public bool Names(string vaultPath) => Vault.Names(vaultPath);

    /// <summary>The save count this home remembers of the claimed vault.</summary>
    /// <returns>Its remembered count, which may be none.</returns>
    internal SeenSaveCount ReadSeenSaveCount() => SeenSaveCount.Read(Home, Vault);

    /// <summary>Remembers the save count of a copy of the claimed vault this home just saved or restored.</summary>
    /// <param name="count">Its count, or null for a copy carrying none, which changes nothing.</param>
    internal void RememberSaveCount(long? count) => SeenSaveCount.Remember(Home, Vault, count);

    /// <summary>This process, as another one is told about it.</summary>
    public VaultOwner Owner { get; }

    /// <summary>Whether this process still holds the vault: false once the claim is released.</summary>
    public bool IsHeld => !_disposed;

    /// <summary>Refuses a write to <paramref name="vaultPath"/> under this claim unless it still holds that vault.</summary>
    /// <param name="vaultPath">The vault about to be written.</param>
    /// <param name="parameter">The caller's name for this claim.</param>
    /// <exception cref="ArgumentException">The claim was released or is on another vault.</exception>
    internal void CheckHolds(string vaultPath, string parameter)
    {
        if (!IsHeld)
        {
            throw new ArgumentException("That claim was released, so it no longer lets this process write the vault.", parameter);
        }

        if (!Vault.Names(vaultPath))
        {
            throw new ArgumentException($"That claim is on another vault than '{vaultPath}'.", parameter);
        }
    }

    /// <summary>Takes the claim on a vault, or says who holds it.</summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <param name="vaultPath">The vault about to be opened or created.</param>
    /// <param name="kind">What kind of process this is.</param>
    /// <param name="claim">The claim, when it was free.</param>
    /// <param name="refusal">Why not, as a sentence naming the holder when one is known.</param>
    /// <returns><see langword="true"/> when this process now holds the vault.</returns>
    /// <remarks>A claim that cannot be recorded at all is refused rather than skipped.</remarks>
    public static bool TryAcquire(
        string home,
        string vaultPath,
        OwnerKind kind,
        [NotNullWhen(true)] out VaultClaim? claim,
        [NotNullWhen(false)] out string? refusal) =>
        TryAcquire(home, vaultPath, kind, out claim, out refusal, out _);

    /// <summary>Takes the claim on a vault, or says who holds it.</summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <param name="vaultPath">The vault about to be opened or created.</param>
    /// <param name="kind">What kind of process this is.</param>
    /// <param name="claim">The claim, when it was free.</param>
    /// <param name="refusal">Why not, as a sentence naming the holder when one is known.</param>
    /// <param name="holder">The process holding the vault, when it is held and names itself.</param>
    /// <returns><see langword="true"/> when this process now holds the vault.</returns>
    public static bool TryAcquire(
        string home,
        string vaultPath,
        OwnerKind kind,
        [NotNullWhen(true)] out VaultClaim? claim,
        [NotNullWhen(false)] out string? refusal,
        out VaultOwner? holder) =>
        TryAcquire(home, vaultPath, kind, ClaimHold.Take, HomeFiles.Create, out claim, out refusal, out holder);

    /// <summary><see cref="TryAcquire(string, string, OwnerKind, out VaultClaim?, out string?, out VaultOwner?)"/> with its two files' opening given, so a test can have the system refuse one.</summary>
    internal static bool TryAcquire(
        string home,
        string vaultPath,
        OwnerKind kind,
        Func<string, ClaimHold> takeLock,
        Func<string, FileStream> createOwner,
        [NotNullWhen(true)] out VaultClaim? claim,
        [NotNullWhen(false)] out string? refusal,
        out VaultOwner? holder)
    {
        claim = null;
        refusal = null;
        holder = null;

        if (FileLocking.IsDisabled)
        {
            refusal = FileLocking.Refusal;
            return false;
        }

        var vault = VaultIdentity.Of(home, vaultPath);
        var directory = Path.Combine(home, DirectoryName);
        var lockPath = Path.Combine(directory, vault.Key + ".lock");
        var ownerPath = Path.Combine(directory, vault.Key + ".owner");

        ClaimHold? held = null;

        try
        {
            HomeFiles.CreateOwnerOnlyFolder(directory);

            try
            {
                held = takeLock(lockPath);
            }
            catch (IOException ex) when (ClaimHold.IsHeldElsewhere(ex))
            {
                holder = Holder(ownerPath);
                refusal = $"this vault is already unlocked in {holder?.Describe() ?? VaultOwner.Unknown}. Lock it there first.";
                return false;
            }

            var owner = new VaultOwner(kind, Environment.ProcessId, vault.Path);

            using (var stream = createOwner(ownerPath))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(Describe(owner));
            }

            claim = new VaultClaim(held, ownerPath, home, vault, owner);
            held = null;
            return true;
        }
        catch (IOException ex) when (KeePassInterop.IsFullDisk(ex))
        {
            refusal = "the disk with keypaste's folder is full, so keypaste couldn't open the vault. Nothing was changed. Free some space, then try again.";
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            refusal = $"keypaste could not record that this process holds the vault, so it was not opened: {ex.Message}";
            return false;
        }
        finally
        {
            held?.Dispose();
        }
    }

    /// <summary>Who holds a vault, as the holder named itself, for display only.</summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <param name="vaultPath">The vault.</param>
    /// <returns>The process its <c>.owner</c> file names, or null when there is none or it cannot be read.</returns>
    /// <remarks>
    /// Only the name is read: the claim is never tried and nothing is created, so the answer can name a holder that has
    /// since died.
    /// </remarks>
    public static VaultOwner? HolderOf(string home, string vaultPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);
        ArgumentException.ThrowIfNullOrEmpty(vaultPath);

        return Holder(Path.Combine(home, DirectoryName, VaultIdentity.Of(home, vaultPath).Key + ".owner"));
    }

    /// <summary>Whether the keypaste app may have a vault open, by its claim's lock, for a command that found no app listening for it.</summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <param name="vaultPath">The vault.</param>
    /// <returns>
    /// True while the claim is held by anything but a keypaste command, or when the look can't tell; false for a name a crashed app
    /// left, whose lock the system let go of.
    /// </returns>
    /// <remarks>
    /// The app holds the claim whether or not it could listen, or listens where this process looks. The name is read first, so on
    /// Windows, where a look could refuse a claim taken in the same instant, no claim file is opened that names no holder.
    /// </remarks>
    public static bool AppMayHold(string home, string vaultPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);
        ArgumentException.ThrowIfNullOrEmpty(vaultPath);

        var claim = Path.Combine(home, DirectoryName, VaultIdentity.Of(home, vaultPath).Key);

        return File.Exists(claim + ".owner")
            && Holder(claim + ".owner")?.Kind != OwnerKind.CommandLine
            && ClaimLook.Look(claim + ".lock") != ClaimState.Free;
    }

    /// <summary>Every holder the claims in <paramref name="home"/> name, as each named itself, for display and for finding an owner to ask.</summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <returns>The holders, by their claim's file name; none when the folder cannot be read.</returns>
    /// <remarks>As with <see cref="HolderOf"/>, a holder can have died since, so only the process that answers decides anything.</remarks>
    public static IReadOnlyList<VaultOwner> Holders(string home)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);

        string[] files;

        try
        {
            files = Directory.GetFiles(Path.Combine(home, DirectoryName), "*.owner");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        Array.Sort(files, StringComparer.Ordinal);
        return [.. files.Select(Holder).OfType<VaultOwner>().Where(owner => owner.VaultPath.Length > 0)];
    }

    /// <summary>Releases the vault for another process.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // The name goes before the hold, so a process that takes the claim next never has its own
        // description deleted.
        try
        {
            HomeFiles.Delete(_ownerPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A stale description names nobody once the lock is free: the next holder overwrites it.
        }

        _lock.Dispose();
    }

    private static string Describe(VaultOwner owner) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"kind={owner.Kind}\npid={owner.ProcessId}\nvault={owner.VaultPath}\n");

    private static VaultOwner? Holder(string ownerPath)
    {
        try
        {
            OwnerKind? kind = null;
            int? pid = null;
            var vault = string.Empty;

            foreach (var line in File.ReadAllLines(ownerPath))
            {
                var separator = line.IndexOf('=', StringComparison.Ordinal);

                if (separator < 0)
                {
                    continue;
                }

                var value = line[(separator + 1)..];

                switch (line[..separator])
                {
                    case "kind" when Enum.TryParse<OwnerKind>(value, out var parsed):
                        kind = parsed;
                        break;
                    case "pid" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number):
                        pid = number;
                        break;
                    case "vault":
                        vault = value;
                        break;
                }
            }

            return kind is { } k && pid is { } p ? new VaultOwner(k, p, vault) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
