extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>The one live item with this name as the project variable of its own it is, or null for any other item or none.</summary>
    internal VariableItem? ReadVariableItem(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // What names it depends on the vault's other variables, so it is taken from their list.
        return Locate(name) is { } found && PathOf(found.Group) is { } path && VariableItemOf(found.Entry, path) is { Name: var own }
            ? VariableItem.ToldApart([.. LiveEntries().Select(entry => VariableItemOf(entry, PathOf(entry.ParentGroup)!)).OfType<VariableItem>()]).FirstOrDefault(item => item.Name == own && string.Equals(item.Name.Uuid, own.Uuid, StringComparison.Ordinal))
            : null;
    }

    /// <summary>A live item as the project variable of its own it is, or null: what every list and page goes by; no value is read.</summary>
    private static VariableItem? VariableItemOf(PwEntry entry, string groupPath)
    {
        // Most items are in no project, which their tags tell at once.
        if (ProjectsOf(entry).Count == 0)
        {
            return null;
        }

        string title = entry.Strings.ReadSafe(PwDefs.TitleField);

        return VariableItem.Of(
            new EntryName(groupPath, title) { Uuid = entry.Uuid.ToHexString() },
            NamesOf(entry.ParentGroup),
            TagsOf(entry),
            VariableFieldsOf(entry, title).Select(field => field.Key).Concat(VariableFilesOf(entry, title).Select(file => file.Key)),
            entry.Binaries.UCount == 0 && entry.Strings.All(field => field.Key == PwDefs.TitleField || (PwDefs.IsStandardField(field.Key) && field.Value.IsEmpty)));
    }

    /// <summary>An item's own fields that a project it is tagged into lists as variables, the standard ones never among them.</summary>
    private static IEnumerable<KeyValuePair<string, ProtectedString>> VariableFieldsOf(PwEntry entry, string title) =>
        entry.Strings.Where(field => !PwDefs.IsStandardField(field.Key) && EnvConvention.IsVariableField(field.Key, title));

    /// <summary>An item's attachments that a project it is tagged into lists as File variables.</summary>
    private static IEnumerable<KeyValuePair<string, ProtectedBinary>> VariableFilesOf(PwEntry entry, string title) =>
        entry.Binaries.Where(file => EnvConvention.IsVariableField(file.Key, title));
}
