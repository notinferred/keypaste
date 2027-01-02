using Keypaste.Core;

namespace Keypaste.Desktop.Session;

/// <summary>What a write read of the vault off the window's thread as it ended, which the window takes only while the vault is the same copy with no change since.</summary>
/// <typeparam name="T">What was read. It must hold no value that would outlive a lock for long, since whoever holds this lets go of it then.</typeparam>
internal sealed class ReadAhead<T>
    where T : class
{
    // Weak, so what was read never keeps a locked vault's copy alive.
    private readonly WeakReference<Vault> _vault;

    private ReadAhead(Vault vault, long at, T read) => (_vault, At, Read) = (new WeakReference<Vault>(vault), at, read);

    /// <summary>The vault's <see cref="Vault.ChangeNumber"/> as it was read.</summary>
    internal long At { get; }

    /// <summary>What was read, whatever changed since.</summary>
    internal T Read { get; }

    /// <summary>Reads the vault now; null when it was changed or saved meanwhile, so a later reading already kept is never put out by an earlier one.</summary>
    internal static ReadAhead<T>? Of(Vault vault, Func<Vault, T> read)
    {
        var at = vault.ChangeNumber;
        var found = read(vault);
        return vault.ChangeNumber == at ? new ReadAhead<T>(vault, at, found) : null;
    }

    /// <summary>What was read, or null once <paramref name="vault"/>, the copy open now, is another or was changed or saved since.</summary>
    internal T? For(Vault vault) => _vault.TryGetTarget(out var read) && ReferenceEquals(read, vault) && vault.ChangeNumber == At ? Read : null;
}
