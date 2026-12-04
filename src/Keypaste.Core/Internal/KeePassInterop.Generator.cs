extern alias KeePass;

using System.Globalization;
using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // An item's custom data holding the generator settings last used for it, as SecretRecipeJson writes them; KeePassXC keeps it and shows it nowhere.
    private const string _generatorSettings = "keypaste.generator-settings";

    // A generated value's custom data naming the UUID of the item it was generated for.
    private const string _generatedFor = "keypaste.generated-for";
    private const string _generatedField = "keypaste.generated-field";

    // A value generated at a browser's request, naming its pairing, which counts against the browsers' own share of the history.
    private const string _generatedForBrowser = "keypaste.generated-for-browser";

    /// <summary>The generator settings an entry remembers, as JSON, or null when it has none or no entry answers to the name.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal string? ReadGeneratorSettings(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? found.Entry.CustomData.Get(_generatorSettings) : null;
    }

    /// <summary>Sets the generator settings an entry remembers, stamped as an edit so a merge takes it.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="json">The settings.</param>
    /// <param name="keepRevision">
    /// Whether to keep the entry as it was in its history first. A merge joins another copy's change only from a version both
    /// keep, so this is false only right after a write to the same entry that kept one.
    /// </param>
    /// <returns>Whether anything changed: false when no entry answers to the name or it already holds these settings.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool WriteGeneratorSettings(EntryName name, string json, bool keepRevision)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found || string.Equals(found.Entry.CustomData.Get(_generatorSettings), json, StringComparison.Ordinal))
        {
            return false;
        }

        if (keepRevision)
        {
            found.Entry.CreateBackup(_database);
        }

        found.Entry.CustomData.Set(_generatorSettings, json);
        MarkEdited(found.Entry);
        return true;
    }

    /// <summary>Keeps a generated value as its own entry in <see cref="ReservedGroups.Generated"/>, then drops the oldest beyond <paramref name="cap"/>.</summary>
    /// <param name="utf8">The value as UTF-8, which the caller zeroes.</param>
    /// <param name="itemUuid">The item it was generated for, or null.</param>
    /// <param name="field">The item's custom field it was generated for, or null for its password.</param>
    /// <param name="cap">How many values of the same kind, the person's own or browsers', the history keeps.</param>
    /// <param name="browserPairing">The browser pairing it was generated for, or null for the person's own.</param>
    /// <returns>The new entry's UUID, as hex.</returns>
    /// <remarks>Browsers' values and the person's are evicted among themselves, so a browser's flood never pushes out the person's own (THREATS.md T-71).</remarks>
    internal string KeepGenerated(byte[] utf8, string? itemUuid, string? field, int cap, string? browserPairing = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        PwEntry kept = new(true, true);
        SetField(kept, PwDefs.TitleField, kept.CreationTime.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        SetField(kept, PwDefs.UserNameField, string.Empty);
        kept.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, utf8));
        SetField(kept, PwDefs.UrlField, string.Empty);
        SetField(kept, PwDefs.NotesField, string.Empty);

        if (itemUuid is not null)
        {
            kept.CustomData.Set(_generatedFor, itemUuid);
        }

        if (field is not null)
        {
            kept.CustomData.Set(_generatedField, field);
        }

        if (browserPairing is not null)
        {
            kept.CustomData.Set(_generatedForBrowser, browserPairing);
        }

        EnsureGroup(ReservedGroups.Generated).AddEntry(kept, true);

        foreach (var (group, entry) in GeneratedNewestFirst().Where(found => (found.Entry.CustomData.Get(_generatedForBrowser) is null) == (browserPairing is null)).Skip(cap))
        {
            Forget(group, entry);
        }

        return kept.Uuid.ToHexString();
    }

    /// <summary>Every kept generated value's entry, newest first, without reading a value.</summary>
    internal IReadOnlyList<GeneratedValue> ReadGenerated()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return
        [
            .. GeneratedNewestFirst().Select(found => new GeneratedValue(
                found.Entry.Uuid.ToHexString(),
                new DateTimeOffset(found.Entry.CreationTime.ToUniversalTime()),
                found.Entry.CustomData.Get(_generatedFor),
                found.Entry.CustomData.Get(_generatedField))
            {
                Browser = found.Entry.CustomData.Get(_generatedForBrowser),
            }),
        ];
    }

    /// <summary>One kept generated value, never as a string, or null when the history holds no entry with that UUID.</summary>
    /// <remarks>The UTF-8 and character copies it is decoded through are zeroed before this returns.</remarks>
    internal SecretBuffer? ReadGeneratedValue(string id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (GeneratedWith(id) is not { } found)
        {
            return null;
        }

        byte[] utf8 = found.Entry.Strings.GetSafe(PwDefs.PasswordField).ReadUtf8();
        char[] chars = new char[Encoding.UTF8.GetCharCount(utf8)];

        try
        {
            Encoding.UTF8.GetChars(utf8, chars);
            var value = new SecretBuffer();
            value.Append(chars);
            return value;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(utf8);
            Array.Clear(chars);
        }
    }

    /// <summary>Deletes one kept generated value for good, tombstoned so a merge does not bring it back.</summary>
    /// <returns>Whether the history held it.</returns>
    internal bool ForgetGenerated(string id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (GeneratedWith(id) is not { } found)
        {
            return false;
        }

        Forget(found.Group, found.Entry);
        return true;
    }

    /// <summary>Deletes every kept generated value for good, each tombstoned.</summary>
    /// <returns>How many there were.</returns>
    internal int ClearGenerated()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var all = InNamedGroups(ReservedGroups.Generated);

        foreach (var (group, entry) in all)
        {
            Forget(group, entry);
        }

        return all.Count;
    }

    /// <summary>The history's entries, newest first by creation time, and among equal times the one added later first.</summary>
    private List<(PwGroup Group, PwEntry Entry)> GeneratedNewestFirst() =>
        [.. InNamedGroups(ReservedGroups.Generated).Select((found, order) => (found, order))
            .OrderByDescending(pair => pair.found.Entry.CreationTime)
            .ThenByDescending(pair => pair.order)
            .Select(pair => pair.found)];

    private (PwGroup Group, PwEntry Entry)? GeneratedWith(string id)
    {
        foreach (var found in InNamedGroups(ReservedGroups.Generated))
        {
            if (string.Equals(found.Entry.Uuid.ToHexString(), id, StringComparison.OrdinalIgnoreCase))
            {
                return found;
            }
        }

        return null;
    }

    private void Forget(PwGroup group, PwEntry entry)
    {
        group.Entries.Remove(entry);
        _database.DeletedObjects.Add(new PwDeletedObject(entry.Uuid, DateTime.UtcNow));
    }
}
