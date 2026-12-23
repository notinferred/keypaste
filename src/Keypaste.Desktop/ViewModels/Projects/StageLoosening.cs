using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What the sheet asks before a stage's new name drops its protection: the rename, that agents stop being asked, and the linked items whose tag moves.</summary>
internal sealed record StageLoosening
{
    internal StageLoosening(StageRename rename)
    {
        var renamed = EntryNameSanitizer.Sanitize(rename.Renamed).Text;
        Question = UseText.RenameStageQuestion(EntryNameSanitizer.Sanitize(rename.Stage).Text, renamed);
        Warning = UseText.StageIsntProtected(renamed);

        // The project's own items hold values typed in it, which nobody knows as items.
        List<string> linked =
        [
            .. rename.Retagged
                .Where(tagged => !string.Equals(tagged.Entry.GroupPath, EnvConvention.GroupPath(rename.Project), StringComparison.Ordinal))
                .Select(tagged => EntryNameSanitizer.Sanitize(tagged.Entry.Title).Text),
        ];
        Items = linked.Count == 0 ? null : UseText.GetTheNewTag(linked);
        Action = UseText.RenameToName(renamed);
    }

    internal string Question { get; }

    internal string Warning { get; }

    internal string? Items { get; }

    internal string Action { get; }
}
