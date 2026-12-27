using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Keypaste.Core.Home;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Recent;

/// <summary>One vault this machine has opened.</summary>
/// <param name="Path">The absolute path, in this platform's own form.</param>
/// <param name="OpenedAt">When it was last opened successfully.</param>
/// <param name="KeyfilePath">The keyfile it was last opened with, or <see langword="null"/>.</param>
/// <param name="HardwareKeySlot">The hardware key slot it was last opened with, 1 or 2, or <see langword="null"/>.</param>
public sealed record RecentVault(string Path, DateTimeOffset OpenedAt, string? KeyfilePath = null, int? HardwareKeySlot = null)
{
    /// <summary>What a later keypaste keeps of it, never read here and written back while the vault is remembered; null for nothing.</summary>
    internal IReadOnlyList<TomlPair>? Later { get; init; }
}

/// <summary>
/// The vaults the desktop app has opened on this machine, most recent first.
/// </summary>
/// <remarks>
/// <para>
/// <b>Only a successful unlock is recorded.</b> Someone who drags in a file they cannot open — a
/// colleague's vault, a file they were sent — leaves nothing behind. The list is a record of what
/// this person has actually used, not of what has been pointed at them.
/// </para>
/// <para>
/// <b>It holds paths and nothing else</b>: each vault's, and the keyfile it last opened with, whose
/// location the desktop remembers as KeePassXC does (T-27), and which hardware key slot it opened with. No entry names, no counts, no
/// fingerprints of the contents, and never key material. SECURITY.md law 5 is about
/// telemetry and this file never leaves the machine, but a vault path is still information about a person — <c>~/work/acme-prod.kdbx</c> says something — which is
/// why it is capped, written owner-only, and forgettable from the UI in one click.
/// </para>
/// <para>
/// <b>Paths are stored with forward slashes, including on Windows.</b> Not a style choice:
/// <see cref="Toml"/> refuses a backslash inside a value, deliberately, so that a selector in
/// <c>clients.toml</c> cannot be written one way and mean another. Rather than weaken that rule for every file the
/// reader parses, this one writes <c>C:/Users/…</c>, which .NET accepts everywhere a path is taken
/// and which <see cref="System.IO.Path.GetFullPath(string)"/> turns back into the native form on the
/// way in. The file stays readable and the parser keeps its guarantee.
/// </para>
/// </remarks>
public static class RecentVaults
{
    /// <summary>How many vaults are remembered.</summary>
    /// <remarks>
    /// Ten is enough to cover every vault a person actually switches between and short enough that
    /// the list stays scannable without a scrollbar on the unlock screen.
    /// </remarks>
    public const int Capacity = 10;

    /// <summary>The section header each entry is written under.</summary>
    public const string SectionName = "vault";

    /// <summary>
    /// The keys a section carries.
    /// </summary>
    /// <remarks>
    /// <c>internal</c> rather than <c>private</c> for the reason <see cref="Audit.AuditText"/>
    /// gives: <c>.editorconfig</c> applies <c>_camelCase</c> to every private field, constants
    /// included, and this repository has no <c>private const</c> anywhere.
    /// </remarks>
    internal const string PathKey = "path";

    /// <inheritdoc cref="PathKey"/>
    internal const string OpenedAtKey = "opened_at";

    /// <inheritdoc cref="PathKey"/>
    internal const string KeyfileKey = "keyfile";

    /// <inheritdoc cref="PathKey"/>
    internal const string HardwareKeySlotKey = "hardware_key_slot";

    private static readonly string[] _header =
    [
        "keypaste remembers which vault files you have opened on this machine.",
        "It holds no item names and no secrets. Delete this file to forget them.",
    ];

    /// <summary>Reads the list.</summary>
    /// <param name="path">The file, from <see cref="KeypasteHome.RecentPath"/>.</param>
    /// <returns>The vaults, most recent first. Empty when there is nothing usable to read.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// <b>Anything wrong with the file means an empty list, and the file is left alone.</b> The same
    /// rule <c>clients.toml</c> follows, for a weaker version of the same reason: this is a
    /// convenience, and a convenience that overwrites a file a human may be part-way through editing
    /// has cost more than it saved. An empty list costs one trip through the file picker.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<RecentVault> Load(string path)
    {
        TryLoad(path, out var vaults, out _);
        return vaults;
    }

    /// <summary>Reads the list, saying why a file that exists could not be read.</summary>
    /// <param name="path">The file, from <see cref="KeypasteHome.RecentPath"/>.</param>
    /// <param name="vaults">What <see cref="Load"/> returns.</param>
    /// <param name="problem">Why the file could not be read or parsed, such as <c>line 3: …</c>; empty otherwise.</param>
    /// <returns><see langword="false"/> when the file exists and could not be read or parsed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static bool TryLoad(string path, out IReadOnlyList<RecentVault> vaults, out string problem)
    {
        ArgumentNullException.ThrowIfNull(path);

        vaults = [];
        problem = string.Empty;
        byte[] bytes;

        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
            return false;
        }

        if (!Toml.TryDecode(bytes, TomlLimits.Paths, out var text, out problem)
            || !Toml.TryParse(text, TomlLimits.Paths, out var document, out problem))
        {
            return false;
        }

        var read = new List<RecentVault>(Capacity);

        foreach (var table in document.Tables)
        {
            if (!string.Equals(table.Name, SectionName, StringComparison.Ordinal)
                || !TryRead(table, out var vault))
            {
                // One malformed section does not discard the rest. Unlike clients.toml, where a
                // row nobody can read refuses every agent request because it may have been the
                // row that said no, a forgotten shortcut is only a forgotten shortcut.
                continue;
            }

            read.Add(vault);
        }

        vaults = Trim(read);
        return true;
    }

    /// <summary>Puts a vault at the front of the list.</summary>
    /// <param name="existing">The list as it stands.</param>
    /// <param name="path">The vault that was opened.</param>
    /// <param name="openedAt">When.</param>
    /// <param name="keyfilePath">The keyfile it was opened with, or <see langword="null"/> for none.</param>
    /// <param name="hardwareKeySlot">The hardware key slot it was opened with, or <see langword="null"/> for none.</param>
    /// <returns>The new list, most recent first, at most <see cref="Capacity"/> long.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="existing"/> or <paramref name="path"/> is null.</exception>
    /// <remarks>
    /// Comparison is by full path. Opening the same vault twice moves it to the front rather than
    /// appearing twice, which is what stops the list filling with one file.
    /// </remarks>
    public static IReadOnlyList<RecentVault> Remember(
        IReadOnlyList<RecentVault> existing,
        string path,
        DateTimeOffset openedAt,
        string? keyfilePath = null,
        int? hardwareKeySlot = null)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(path);

        var full = System.IO.Path.GetFullPath(path);
        var keyfile = string.IsNullOrEmpty(keyfilePath) ? null : System.IO.Path.GetFullPath(keyfilePath);
        var vaults = new List<RecentVault> { new(full, openedAt, keyfile, hardwareKeySlot) { Later = existing.FirstOrDefault(vault => Same(vault.Path, full))?.Later } };

        foreach (var vault in existing)
        {
            if (!Same(vault.Path, full))
            {
                vaults.Add(vault);
            }
        }

        return Trim(vaults);
    }

    /// <summary>Removes a vault from the list.</summary>
    /// <param name="existing">The list as it stands.</param>
    /// <param name="path">The vault to forget.</param>
    /// <returns>The list without it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="existing"/> or <paramref name="path"/> is null.</exception>
    public static IReadOnlyList<RecentVault> Forget(IReadOnlyList<RecentVault> existing, string path)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(path);

        var full = System.IO.Path.GetFullPath(path);
        return [.. existing.Where(vault => !Same(vault.Path, full))];
    }

    /// <summary>Writes the list, replacing whatever was there.</summary>
    /// <param name="path">The file, from <see cref="KeypasteHome.RecentPath"/>.</param>
    /// <param name="vaults">The vaults, most recent first.</param>
    /// <returns><see langword="true"/> when the file was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> or <paramref name="vaults"/> is null.</exception>
    /// <remarks>
    /// Owner-only on Unix. On Windows the file inherits the profile's ACL, which is the same
    /// protection <c>audit.jsonl</c> already relies on and is stated rather than implied.
    /// A failure to write is swallowed: losing a shortcut is not worth interrupting anybody.
    /// A vault whose path the file cannot hold is left out and a keyfile it cannot hold costs only
    /// the keyfile, so one such path never makes the file unreadable and empties the list. What a later keypaste keeps is left out
    /// where it doesn't fit what the file is read at, for the same reason.
    /// </remarks>
    public static bool Save(string path, IReadOnlyList<RecentVault> vaults)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(vaults);

        var written = Written(vaults, withLater: true);

        if (written.Length > TomlLimits.Paths.Bytes)
        {
            written = Written(vaults, withLater: false);
        }

        try
        {
            HomeFiles.Replace(path, written);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static byte[] Written(IReadOnlyList<RecentVault> vaults, bool withLater)
    {
        var writer = new TomlWriter(TomlLimits.Paths);

        foreach (var line in _header)
        {
            writer.Comment(line);
        }

        writer.BlankLine();

        foreach (var vault in vaults.Where(candidate => writer.CanWrite(PathKey, Portable(candidate.Path))).Take(Capacity))
        {
            writer
                .Table(SectionName)
                .Text(PathKey, Portable(vault.Path))
                .Text(OpenedAtKey, vault.OpenedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));

            if (vault.KeyfilePath is { } keyfile && writer.CanWrite(KeyfileKey, Portable(keyfile)))
            {
                writer.Text(KeyfileKey, Portable(keyfile));
            }

            if (vault.HardwareKeySlot is { } slot)
            {
                writer.Number(HardwareKeySlotKey, slot);
            }

            var left = TomlLimits.Paths.Pairs - 2 - (vault.KeyfilePath is null ? 0 : 1) - (vault.HardwareKeySlot is null ? 0 : 1);

            foreach (var later in withLater ? (vault.Later ?? []).Take(left) : [])
            {
                Write(writer, later);
            }

            writer.BlankLine();
        }

        return Encoding.UTF8.GetBytes(writer.ToString());
    }

    /// <summary>
    /// A path written the way this file writes it: absolute, with Windows' separators as forward slashes.
    /// </summary>
    /// <param name="path">Any path.</param>
    /// <returns>The full path, with forward slashes on Windows.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    /// <remarks>
    /// On Unix a backslash is part of a file name, and a slash in its place would name another file, so it is kept
    /// and the path is one the file cannot hold.
    /// </remarks>
    public static string Portable(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var full = System.IO.Path.GetFullPath(path);
        return OperatingSystem.IsWindows() ? full.Replace('\\', '/') : full;
    }

    // What the file was read with it can hold again; the reader's own limits bound how much.
    private static void Write(TomlWriter writer, TomlPair pair)
    {
        switch (pair.Value.Kind)
        {
            case TomlValueKind.Text when writer.CanWrite(pair.Key, pair.Value.Text):
                writer.Text(pair.Key, pair.Value.Text);
                break;
            case TomlValueKind.Number:
                writer.Number(pair.Key, pair.Value.Number);
                break;
            case TomlValueKind.Array when writer.CanWriteStrings(pair.Key, pair.Value.Items):
                writer.Strings(pair.Key, pair.Value.Items);
                break;
        }
    }

    private static bool TryRead(TomlTable table, [NotNullWhen(true)] out RecentVault? vault)
    {
        vault = null;

        if (!table.TryGet(PathKey, out var pair) || pair.Value.Kind != TomlValueKind.Text)
        {
            return false;
        }

        if (FullPath(pair.Value.Text) is not { } full)
        {
            return false;
        }

        var openedAt = table.TryGet(OpenedAtKey, out var when)
            && when.Value.Kind == TomlValueKind.Text
            && DateTimeOffset.TryParse(
                when.Value.Text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var parsed)
                ? parsed
                : DateTimeOffset.MinValue;

        // A keyfile that cannot be read back costs the shortcut to it and never the vault's row.
        var keyfile = table.TryGet(KeyfileKey, out var named) && named.Value.Kind == TomlValueKind.Text
            ? FullPath(named.Value.Text)
            : null;

        int? slot = table.TryGet(HardwareKeySlotKey, out var slotted)
            && slotted.Value.Kind == TomlValueKind.Number
            && slotted.Value.Number is 1 or 2
                ? slotted.Value.Number
                : null;

        vault = new RecentVault(full, openedAt, keyfile, slot)
        {
            Later = table.Pairs.Where(each => each.Key is not (PathKey or OpenedAtKey or KeyfileKey or HardwareKeySlotKey)).ToList() is { Count: > 0 } later ? later : null,
        };
        return true;
    }

    private static string? FullPath(string text)
    {
        if (text.Length == 0)
        {
            return null;
        }

        try
        {
            return System.IO.Path.GetFullPath(text);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static List<RecentVault> Trim(List<RecentVault> vaults) =>
        vaults.Count <= Capacity ? [.. vaults] : [.. vaults.Take(Capacity)];

    /// <summary>
    /// Whether two paths name the same file, by the rules of this platform.
    /// </summary>
    /// <remarks>
    /// The rule is <see cref="PathIdentity.Comparison"/>, not a second copy of it. Not
    /// <see cref="PathIdentity.SameFile"/>: this list is compared on every load, resolving links
    /// would put filesystem calls on that path, and two remembered entries that reach one file by
    /// different names are two things a person picked and should keep seeing.
    /// </remarks>
    private static bool Same(string left, string right) =>
        string.Equals(left, right, PathIdentity.Comparison);
}
