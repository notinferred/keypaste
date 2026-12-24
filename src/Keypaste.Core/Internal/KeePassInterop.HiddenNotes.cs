extern alias KeePass;

using System.Buffers;
using System.Text.Json;
using KeePass::KeePassLib;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // An entry's custom data naming, in a JSON list of field names, each note the person hid on screen; "Notes" is KeePass's own. An entry with none keeps nothing.
    private const string _hiddenNotes = "keypaste.hidden-notes";

    /// <summary>The item's own Notes as a field: a Note, with the protection the file held for it and whether the person hid it; null when no entry has this name.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal EntryField? ReadNotesField(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? NotesFieldOf(found.Entry) : null;
    }

    private static EntryField NotesFieldOf(PwEntry entry) =>
        new(PwDefs.NotesField, entry.Strings.Get(PwDefs.NotesField)?.IsProtected == true, IsReadOnly: false)
        {
            Type = FieldType.Note,
            IsMarkedHidden = HiddenNotesOf(entry).Hides(PwDefs.NotesField),
            IsHideKeptByNewer = HiddenNotesOf(entry).Unread is not null,
        };

    /// <summary>Hides one of an entry's notes on screen, or shows it again, as one edit with one history revision.</summary>
    /// <returns>0 when there is no such entry or note, it is already so, or the mark is one this version can't read, otherwise 1.</returns>
    /// <remarks>
    /// A custom field keeps its protection either way. The item's own Notes, protected by another app, loses that flag in memory when shown,
    /// as KeePassLib's writer drops it from the file at any save.
    /// </remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal int SetNoteHidden(EntryName name, string field, bool hidden)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found || !HoldsNote(found.Entry, field))
        {
            return 0;
        }

        HiddenNotes marked = HiddenNotesOf(found.Entry);
        bool unprotects = !hidden && field == PwDefs.NotesField && found.Entry.Strings.Get(field).IsProtected;

        if (marked.Unread is not null || (marked.Hides(field) == hidden && !unprotects))
        {
            return 0;
        }

        KeepRevision(found.Entry);

        if (hidden)
        {
            marked.Names.Add(field);
        }
        else
        {
            marked.Names.Remove(field);
        }

        if (unprotects)
        {
            found.Entry.Strings.Set(field, found.Entry.Strings.Get(field).WithProtection(false));
        }

        WriteHiddenNotes(found.Entry, marked);
        MarkEdited(found.Entry);
        return 1;
    }

    private static bool HoldsNote(PwEntry entry, string field) => field == PwDefs.NotesField ? Holds(entry, field) : IsHeld(entry, field);

    /// <summary>Whether a mark for this note still hides something: the entry holds it, or, for its own Notes, a version in History does.</summary>
    private static bool KeepsNote(PwEntry entry, string field) =>
        HoldsNote(entry, field) || (field == PwDefs.NotesField && entry.History.Any(version => Holds(version, field)));

    /// <summary>The names an entry's mark holds, or the mark as it is stored when it is not a list of names.</summary>
    private static HiddenNotes HiddenNotesOf(PwEntry entry)
    {
        if (entry.CustomData.Get(_hiddenNotes) is not { } stored)
        {
            return new HiddenNotes([], null);
        }

        try
        {
            using var document = JsonDocument.Parse(stored);

            if (document.RootElement.ValueKind == JsonValueKind.Array && document.RootElement.EnumerateArray().All(name => name.ValueKind == JsonValueKind.String))
            {
                return new HiddenNotes(new HashSet<string>(document.RootElement.EnumerateArray().Select(name => name.GetString()!), StringComparer.Ordinal), null);
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // A later version may keep it in another form, so it is kept as it is. A name that is no text, such as half a character, is the InvalidOperationException.
        }

        return new HiddenNotes([], stored);
    }

    private static void WriteHiddenNotes(PwEntry entry, HiddenNotes marked)
    {
        if (marked.Unread is { } unread)
        {
            entry.CustomData.Set(_hiddenNotes, unread);
            return;
        }

        List<string> held = [.. marked.Names.Where(name => KeepsNote(entry, name)).Order(StringComparer.Ordinal)];

        if (held.Count == 0)
        {
            entry.CustomData.Remove(_hiddenNotes);
            return;
        }

        ArrayBufferWriter<byte> buffer = new();

        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartArray();
            held.ForEach(writer.WriteStringValue);
            writer.WriteEndArray();
        }

        entry.CustomData.Set(_hiddenNotes, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    /// <summary>Drops from the mark each note it no longer hides anything of (<see cref="KeepsNote"/>), so a later one of the same name starts readable.</summary>
    private static void PruneHiddenNotes(PwEntry entry)
    {
        if (entry.CustomData.Exists(_hiddenNotes))
        {
            WriteHiddenNotes(entry, HiddenNotesOf(entry));
        }
    }

    /// <summary>The marks an edit leaves: a renamed note keeps its own, and a removed one or one given another type loses it.</summary>
    private static HiddenNotes HiddenNotesAfter(PwEntry entry, ItemEdit edit)
    {
        (HashSet<string> before, string? unread) = HiddenNotesOf(entry);
        HashSet<string> after = new(before, StringComparer.Ordinal);
        after.ExceptWith(edit.Fields.Select(field => field.From).OfType<string>());
        after.UnionWith(edit.Fields
            .Where(field => field.From is { } from && before.Contains(from) && field.To is not null && field.Type is null or FieldType.Note)
            .Select(field => field.To!));
        return new HiddenNotes(after, unread);
    }

    /// <summary>Marks a note hidden beside what the entry's mark already names, in custom data alone.</summary>
    private static void MarkHidden(PwEntry entry, string field)
    {
        HiddenNotes marked = HiddenNotesOf(entry);
        marked.Names.Add(field);
        WriteHiddenNotes(entry, marked);
    }

    /// <summary>
    /// Marks hidden the Notes that arrived protected from another app, of each item and of each of its versions, since KeePassLib's writer drops
    /// that flag at every save. A version keeps its own mark, so emptied Notes stay hidden in it while later ones start readable. Like a kind a
    /// save keeps, it moves no modification time, and it is written only by a save or a merge made for another reason.
    /// </summary>
    private void KeepArrivedProtection()
    {
        foreach (PwEntry entry in _database.RootGroup.GetEntries(true).SelectMany(entry => entry.History.Prepend(entry)))
        {
            if (ArrivedProtected(entry) && !HiddenNotesOf(entry).Hides(PwDefs.NotesField))
            {
                WriteHiddenNotes(entry, HiddenNow(entry));
            }
        }
    }

    private static bool ArrivedProtected(PwEntry entry) => Holds(entry, PwDefs.NotesField) && entry.Strings.Get(PwDefs.NotesField).IsProtected;

    /// <summary>What an entry's mark says, and its own Notes while they are protected as another app left them, which no save has marked yet.</summary>
    private static HiddenNotes HiddenNow(PwEntry entry)
    {
        HiddenNotes marked = HiddenNotesOf(entry);

        if (ArrivedProtected(entry))
        {
            marked.Names.Add(PwDefs.NotesField);
        }

        return marked;
    }

    /// <summary>What an entry's mark says.</summary>
    /// <param name="Names">The notes it names.</param>
    /// <param name="Unread">The mark as stored when this version can't read it, which hides every note and is written back unchanged; otherwise null.</param>
    private readonly record struct HiddenNotes(HashSet<string> Names, string? Unread)
    {
        internal bool Hides(string name) => Unread is not null || Names.Contains(name);

        internal bool SameAs(HiddenNotes other) => Unread == other.Unread && Names.SetEquals(other.Names);

        /// <summary>The notes either names; a mark this version can't read is kept, this one's first.</summary>
        internal HiddenNotes With(HiddenNotes other) => new([.. Names.Union(other.Names, StringComparer.Ordinal)], Unread ?? other.Unread);
    }
}
