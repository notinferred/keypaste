extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;
using KeePass::KeePassLib.Utility;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>
    /// Gives each value the file keeps as plain text the line ends it is read back with. A KDBX file is XML, which reads <c>\r\n</c> and a
    /// lone <c>\r</c> as <c>\n</c>, so a value holding one, as a paste on Windows does, would not be the value the file holds. A value the
    /// file protects is written as bytes and keeps its own. It changes no line's words and moves no modification time.
    /// </summary>
    private void GiveLineEndsTheFileKeeps()
    {
        foreach (PwEntry entry in _database.RootGroup.GetEntries(true).SelectMany(entry => entry.History.Prepend(entry)))
        {
            foreach (string name in entry.Strings.Where(field => !IsWrittenProtected(field.Key, field.Value) && HoldsCarriageReturn(field.Value)).Select(field => field.Key).ToList())
            {
                ProtectedString held = entry.Strings.Get(name);
                entry.Strings.Set(name, new ProtectedString(held.IsProtected, StrUtil.NormalizeNewLines(held.ReadString(), false)));
            }
        }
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
