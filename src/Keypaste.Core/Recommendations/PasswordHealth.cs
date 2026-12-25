using System.Globalization;

namespace Keypaste.Core.Recommendations;

/// <summary>What is wrong with an item's password, or with the item, that Recommendations reports.</summary>
public enum PasswordProblem
{
    /// <summary>KeePass's estimate rates the password below <see cref="PasswordHealthCheck.StrongBits"/>.</summary>
    Weak,

    /// <summary>Another item holds the same password.</summary>
    Reused,

    /// <summary>The item's expiry date is at or before the time of the check.</summary>
    Expired,
}

/// <summary>One item whose password is weak or reused, or that has expired, named by item and never by value.</summary>
/// <param name="Entry">The item.</param>
/// <param name="EntryUuid">The item's KDBX identifier as hex, which survives a rename.</param>
/// <param name="Problem">What is wrong.</param>
/// <param name="Shared">The items holding the same password, this one among them, for <see cref="PasswordProblem.Reused"/>; otherwise null.</param>
/// <param name="ExpiredUtc">When the item expired, for <see cref="PasswordProblem.Expired"/>; otherwise null.</param>
public sealed record PasswordFinding(
    EntryName Entry,
    string EntryUuid,
    PasswordProblem Problem,
    SharedPassword? Shared,
    DateTimeOffset? ExpiredUtc)
{
    /// <summary>This item among <see cref="Shared"/>'s holders, told apart by reference since a file can hold two items under one UUID.</summary>
    public CheckedItem? Holder { get; init; }

    /// <summary>What a dismissal remembers: the problem, and for an expiry when it was, so a new expiry that passes is listed again.</summary>
    public string Key => Problem switch
    {
        PasswordProblem.Weak => "weak",
        PasswordProblem.Reused => "reused",
        _ => string.Create(CultureInfo.InvariantCulture, $"expired@{ExpiredUtc?.UtcDateTime:O}"),
    };
}

/// <summary>One password several items hold, by the items alone: never the value, nor a digest of it.</summary>
/// <remarks>One instance stands for one password in one check, and every item's finding refers to it, so their number grows with the items and not with its square.</remarks>
public sealed class SharedPassword
{
    internal SharedPassword(IReadOnlyList<CheckedItem> holders) => Holders = holders;

    /// <summary>Every item holding it, left out of the checks or not, in tree order.</summary>
    public IReadOnlyList<CheckedItem> Holders { get; }
}

/// <summary>Finds weak, reused and expired passwords in the process holding the vault, with no network request.</summary>
/// <remarks>
/// <para>
/// It reads the password of every live item outside keypaste's own groups. KeePass's own estimator
/// rates each, and passwords are compared by an HMAC under a key drawn for that one read and zeroed
/// after it, so no value and no digest that could confirm a guess outlives the check. Custom fields
/// are not read. An empty password, or one holding a placeholder such as <c>{REF:…}</c>, whose text
/// is not the password it fills in to, is neither rated nor compared.
/// </para>
/// <para>
/// An item KeePass or KeePassXC leaves out of quality checks and reports is not reported, though its
/// password still counts as reused by another item holding it.
/// </para>
/// </remarks>
public static class PasswordHealthCheck
{
    /// <summary>The fewest bits KeePass's estimate gives a password that is not weak.</summary>
    public const uint StrongBits = 64;

    /// <summary>Checks every live item outside keypaste's own groups.</summary>
    /// <param name="vault">The unlocked vault.</param>
    /// <param name="now">The time an expiry is compared with.</param>
    /// <returns>The findings, by item in tree order and then by problem.</returns>
    public static IReadOnlyList<PasswordFinding> Scan(Vault vault, DateTimeOffset now) => Check(vault, now).Findings;

    /// <summary>Checks every live item outside keypaste's own groups, and says which it rated strong.</summary>
    /// <param name="vault">The unlocked vault.</param>
    /// <param name="now">The time an expiry is compared with.</param>
    /// <returns>The findings, as <see cref="Scan"/> returns them, and the items whose password is none of weak, reused or expired.</returns>
    public static PasswordHealthReport Check(Vault vault, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var items = vault.ReadPasswordHealth();
        List<(EntryPasswordHealth Read, CheckedItem Checked)> every = [.. items.Select(item => (item, new CheckedItem(item.Entry, item.Uuid, item.Excluded)))];
        var shared = every.Where(item => item.Read.Digest is not null)
            .GroupBy(item => item.Read.Digest!, item => item.Checked, StringComparer.Ordinal)
            .Where(holders => holders.Skip(1).Any())
            .ToDictionary(holders => holders.Key, holders => new SharedPassword([.. holders]), StringComparer.Ordinal);
        List<PasswordFinding> findings = [];
        HashSet<string> strong = new(StringComparer.Ordinal);

        foreach (var (item, holder) in every.Where(item => !item.Read.Excluded))
        {
            if (item.Bits < StrongBits)
            {
                findings.Add(new PasswordFinding(item.Entry, item.Uuid, PasswordProblem.Weak, null, null));
            }

            if (item.Digest is { } digest && shared.TryGetValue(digest, out var password))
            {
                findings.Add(new PasswordFinding(item.Entry, item.Uuid, PasswordProblem.Reused, password, null) { Holder = holder });
            }

            if (item.Expires is { } expires && expires <= now)
            {
                findings.Add(new PasswordFinding(item.Entry, item.Uuid, PasswordProblem.Expired, null, expires));
            }

            if (item.Bits >= StrongBits && (findings.Count == 0 || findings[^1].EntryUuid != item.Uuid))
            {
                strong.Add(item.Uuid);
            }
        }

        return new PasswordHealthReport(findings, strong)
        {
            Items = [.. every.Select(item => item.Checked)],
        };
    }
}

/// <summary>What one check found: its findings, and the UUIDs, as hex, of the items whose password it rated strong.</summary>
/// <remarks>An item left out of quality checks, or whose password is empty or a placeholder, is in neither.</remarks>
public sealed record PasswordHealthReport(IReadOnlyList<PasswordFinding> Findings, IReadOnlySet<string> StrongUuids)
{
    /// <summary>Every item the check read, left out or not, in tree order.</summary>
    public IReadOnlyList<CheckedItem> Items { get; init; } = [];
}

/// <summary>One item the check read.</summary>
/// <param name="Entry">The item.</param>
/// <param name="Uuid">Its KDBX identifier as hex.</param>
/// <param name="LeftOut">Whether it is left out of the checks.</param>
public sealed record CheckedItem(EntryName Entry, string Uuid, bool LeftOut);

/// <summary>One live item's password rating and expiry, as the check reads them.</summary>
/// <param name="Entry">The item.</param>
/// <param name="Uuid">Its KDBX identifier as hex.</param>
/// <param name="Bits">KeePass's estimate of the password, or null when it is empty or holds a placeholder.</param>
/// <param name="Digest">An HMAC of the password that only equal passwords in the same read share, or null as for <paramref name="Bits"/>.</param>
/// <param name="Expires">When the item expires, or null when it does not.</param>
/// <param name="Excluded">Whether the item is left out of quality checks and reports.</param>
internal sealed record EntryPasswordHealth(EntryName Entry, string Uuid, uint? Bits, string? Digest, DateTimeOffset? Expires, bool Excluded)
{
    public override string ToString() => Entry.Title;
}
