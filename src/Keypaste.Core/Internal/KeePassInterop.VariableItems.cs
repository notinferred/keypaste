extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>Each live item that is a project variable of its own (<see cref="VariableItem"/>), from the projects' folders alone; no value is read.</summary>
    internal IReadOnlyList<VariableItem> ReadVariableItems()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        PwGroup? bin = Bin();
        List<VariableItem> items = [];

        foreach (PwGroup root in _database.RootGroup.Groups)
        {
            if (ReferenceEquals(root, bin) || !string.Equals(root.Name, EnvConvention.RootGroup, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (PwGroup project in root.Groups)
            {
                if (ReferenceEquals(project, bin))
                {
                    continue;
                }

                string groupPath = ChildPath(root.Name, project.Name);

                foreach (PwEntry entry in project.Entries)
                {
                    if (VariableItemOf(entry, groupPath) is { } item)
                    {
                        items.Add(item);
                    }
                }
            }
        }

        return VariableItem.ToldApart(items);
    }

    /// <summary>The one live item with this name as the project variable of its own it is, or null for any other item or none.</summary>
    internal VariableItem? ReadVariableItem(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // What names it depends on the vault's other variables, so it is taken from their list.
        return Locate(name) is { } found && PathOf(found.Group) is { } path && VariableItemOf(found.Entry, path) is { Name: var own }
            ? ReadVariableItems().FirstOrDefault(item => item.Name == own && string.Equals(item.Name.Uuid, own.Uuid, StringComparison.Ordinal))
            : null;
    }

    private static VariableItem? VariableItemOf(PwEntry entry, string groupPath)
    {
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
