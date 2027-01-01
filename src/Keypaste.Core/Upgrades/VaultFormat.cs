using System.Globalization;

namespace Keypaste.Core.Upgrades;

/// <summary>
/// The vault's format version: which shape of keypaste's own data a vault holds, kept in the root group's custom data, which KeePassXC
/// keeps and ignores. A vault without one was last written by keypaste 1.0.2 or earlier, or by another program.
/// </summary>
public static class VaultFormat
{
    /// <summary>The version this build writes: field types, Secret and Note, and project variables as their own items.</summary>
    /// <remarks>
    /// Anything this build would misread needs a higher number, which it refuses. That is a value it reads in another shape or meaning, and
    /// anything that must hold more tightly than it would hold it, such as a field type stricter than a Secret, which is what an unknown
    /// type counts as. What it can leave unread needs none: a new key under <c>keypaste.</c>, a new part of a record it knows, a new type no
    /// stricter than a Secret or a new state of a link that may ask are kept as written and written back.
    /// Every later mark starts with a digit: one that doesn't is taken for damage, and the person is then offered to replace the file.
    /// </remarks>
    public const int Current = 1;

    /// <summary>The root group's custom-data key holding the version, as a decimal number.</summary>
    internal const string Key = "keypaste.format";

    /// <summary>The version a stored value names: 0 for none, null for a value no build of keypaste writes.</summary>
    /// <param name="stored">The stored value, or null when the vault keeps none.</param>
    /// <returns>The version, or null.</returns>
    internal static int? Read(string? stored) =>
        stored is null ? 0
        : int.TryParse(stored, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version
        : null;

    /// <summary>Why this build can't read a vault with this stored value, or null when it can.</summary>
    /// <param name="stored">The stored value, or null when the vault keeps none.</param>
    /// <param name="isAnotherVault">Whether the file is another vault than the open one it was read to reload or merge.</param>
    internal static VaultFormatException? Refusal(string? stored, bool isAnotherVault) =>
        Read(stored) is >= 0 and <= Current ? null
        // Every later mark starts with a digit (Current).
        : stored is [>= '0' and <= '9', ..] ? new VaultFormatTooNewException { IsAnotherVault = isAnotherVault }
        : new VaultFormatDamagedException { IsAnotherVault = isAnotherVault };

    /// <summary>The value written for <see cref="Current"/>.</summary>
    internal static string Written => Current.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Raised when a vault's format version is one this build can't read, so nothing opens it here.</summary>
public abstract class VaultFormatException : VaultException
{
    /// <summary>Creates the exception.</summary>
    protected VaultFormatException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">A description of the failure.</param>
    protected VaultFormatException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and cause.</summary>
    /// <param name="message">A description of the failure.</param>
    /// <param name="innerException">The underlying failure.</param>
    protected VaultFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Whether the file is another vault than the open one it was read to reload or merge.</summary>
    public bool IsAnotherVault { get; internal init; }
}

/// <summary>Raised when a vault was written by a newer keypaste, whose data this build would misread, so nothing opens it here.</summary>
public sealed class VaultFormatTooNewException : VaultFormatException
{
    /// <summary>What a person is told.</summary>
    public const string Text =
        "This vault was saved by a newer keypaste, which keeps it in a format this version can't read. Update keypaste to open it; KeePassXC still opens it.";

    /// <summary>Creates the exception with <see cref="Text"/>.</summary>
    public VaultFormatTooNewException()
        : base(Text)
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">A description of the failure.</param>
    public VaultFormatTooNewException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and cause.</summary>
    /// <param name="message">A description of the failure.</param>
    /// <param name="innerException">The underlying failure.</param>
    public VaultFormatTooNewException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Raised when a vault's format version is a value no keypaste writes, so which shape its data has can't be told and nothing opens it here.</summary>
public sealed class VaultFormatDamagedException : VaultFormatException
{
    /// <summary>What a person is told.</summary>
    public const string Text =
        "The mark that says which format this vault is in is damaged, so keypaste can't read it. KeePassXC still opens it, and you can restore a backup in keypaste.";

    /// <summary>Creates the exception with <see cref="Text"/>.</summary>
    public VaultFormatDamagedException()
        : base(Text)
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">A description of the failure.</param>
    public VaultFormatDamagedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and cause.</summary>
    /// <param name="message">A description of the failure.</param>
    /// <param name="innerException">The underlying failure.</param>
    public VaultFormatDamagedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
