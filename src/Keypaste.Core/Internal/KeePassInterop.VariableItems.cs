extern alias KeePass;

using KeePass::KeePassLib;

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
                    if (VariableStagesOf(entry) is { Count: > 0 } stages)
                    {
                        items.Add(new VariableItem(new EntryName(groupPath, ReadField(entry, PwDefs.TitleField)) { Uuid = entry.Uuid.ToHexString() }, stages));
                    }
                }
            }
        }

        return items;
    }

    /// <summary>The stages the one live item with this name is a variable of, empty when it is no variable's own item, or null when the vault holds none.</summary>
    internal IReadOnlyList<ProjectMembership>? VariableStagesOf(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? VariableStagesOf(found.Entry) : null;
    }

    private static IReadOnlyList<ProjectMembership> VariableStagesOf(PwEntry entry) =>
        VariableItem.StagesOf(
            NamesOf(entry.ParentGroup),
            ReadField(entry, PwDefs.TitleField),
            TagsOf(entry),
            entry.Strings.Select(field => field.Key).Concat(entry.Binaries.Select(file => file.Key)));
}
