extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;
using KeePass::KeePassLib.Utility;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>A text as the file gives back one it keeps as plain text: without the characters XML can't hold, which the format leaves out unsaid. A value the file protects keeps them.</summary>
    internal static string AsSaved(string text) => StrUtil.SafeXmlString(text);

    /// <summary>Whether the format can hold every character of a text. An emoji is held whole; half of one is not.</summary>
    internal static bool CanHold(string text) => string.Equals(AsSaved(text), text, StringComparison.Ordinal);

    /// <summary>Refuses a value the file would keep as plain text without one of its characters, naming its field and never the value.</summary>
    /// <exception cref="VaultException">The file can't hold it.</exception>
    private void RefuseUnstorable(string field, ProtectedString value)
    {
        if (!IsStorable(field, value))
        {
            throw new VaultException($"The {Shown(field)} field {Requests.SaveRequestRules.Unstorable}. Delete that character, or type the text again.");
        }
    }

    private void RefuseUnstorable(PwEntry entry)
    {
        foreach (KeyValuePair<string, ProtectedString> field in entry.Strings)
        {
            RefuseUnstorable(field.Key, field.Value);
        }
    }

    /// <summary>
    /// Refuses a save while an item holds a value the file can't, which one copied or merged from a vault that protects the field can, and names
    /// both. An earlier version loses the character instead: nobody can edit one, so it would stop every later save.
    /// </summary>
    /// <exception cref="VaultException">An item holds one; the file and the open vault stay as they are.</exception>
    private void SettleUnstorable()
    {
        foreach (PwEntry entry in _database.RootGroup.GetEntries(true))
        {
            if (Unstorable(entry).FirstOrDefault() is { } held)
            {
                var item = EntryNameSanitizer.Sanitize(ReadField(entry, PwDefs.TitleField)).Text;
                throw new VaultException($"keypaste did not save: the {Shown(held)} field of '{item}' {Requests.SaveRequestRules.Unstorable}. Edit the item to delete that character, then save again.");
            }

            foreach (PwEntry version in entry.History)
            {
                foreach (string name in Unstorable(version))
                {
                    ProtectedString kept = version.Strings.Get(name)!;
                    version.Strings.Set(name, new ProtectedString(kept.IsProtected, AsSaved(kept.ReadString())));
                }
            }
        }
    }

    private List<string> Unstorable(PwEntry entry) =>
        [.. entry.Strings.Where(field => !IsStorable(field.Key, field.Value)).Select(field => field.Key)];

    private bool IsStorable(string field, ProtectedString value) => IsWrittenProtected(field, value) || CanHold(value.ReadString());

    private static string Shown(string field) => field switch
    {
        PwDefs.UserNameField => "Username",
        PwDefs.UrlField => "Website",
        _ => EntryNameSanitizer.Sanitize(field).Text,
    };

    /// <summary>
    /// Gives each value the file keeps as plain text the line ends every program keeps. KeePass and KeePassXC write a carriage return as it is,
    /// which XML then reads as <c>\n</c>, so their next save would change a value holding one, as a paste on Windows does: its stored type and
    /// marks would stop holding, and a merge would see a change nobody made. A value the file protects is written as bytes and keeps its own.
    /// It changes no line's words and moves no modification time.
    /// </summary>
    private void GiveLineEndsTheFileKeeps()
    {
        foreach (PwEntry entry in _database.RootGroup.GetEntries(true).SelectMany(entry => entry.History.Prepend(entry)))
        {
            List<string> names = [.. entry.Strings.Where(field => !IsWrittenProtected(field.Key, field.Value) && HoldsCarriageReturn(field.Value)).Select(field => field.Key)];

            if (names.Count > 0)
            {
                GiveLineEndsTheFileKeeps(entry, names);
            }
        }
    }

    /// <summary>
    /// Gives these values of an entry the file's line ends. A stored type or an agent's mark that held for the value still holds: each is bound
    /// to the value as it was, so it is bound again. One that no longer held stays so.
    /// </summary>
    internal static void GiveLineEndsTheFileKeeps(PwEntry entry, IReadOnlyList<string> names)
    {
        List<string> typed = MatchingFingerprints(entry, names);
        List<string> typedFor = HoldingMarks(entry, names, _typedFor);
        List<string> suppliedBy = HoldingMarks(entry, names, _suppliedBy);

        foreach (string name in names)
        {
            ProtectedString held = entry.Strings.Get(name)!;
            entry.Strings.Set(name, new ProtectedString(held.IsProtected, StrUtil.NormalizeNewLines(held.ReadString(), false)));
        }

        RenewFingerprints(entry, typed);
        RenewMarks(entry, typedFor, _typedFor);
        RenewMarks(entry, suppliedBy, _suppliedBy);
    }

    // KeePassLib's writer takes the vault's own choice for a standard field, whatever the item's flag says.
    private bool IsWrittenProtected(string field, ProtectedString value) =>
        PwDefs.IsStandardField(field) ? _database.MemoryProtection.GetProtection(field) : value.IsProtected;

    private static bool HoldsCarriageReturn(ProtectedString value)
    {
        if (!value.IsProtected)
        {
            return value.ReadString().Contains('\r', StringComparison.Ordinal);
        }

        char[] text = value.ReadChars();

        try
        {
            return text.AsSpan().Contains('\r');
        }
        finally
        {
            MemUtil.ZeroArray(text);
        }
    }
}
