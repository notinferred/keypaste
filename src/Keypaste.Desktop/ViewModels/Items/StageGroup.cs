using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One project's line in Details' Projects row for an item in several stages: the project's name, then each stage, then what is true of them all.</summary>
internal sealed class StageGroup
{
    /// <param name="project">The project's own name.</param>
    /// <param name="stages">The item's stages in it, in the order they are listed.</param>
    internal StageGroup(string project, IReadOnlyList<EnvironmentRow> stages)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stages);

        var shared = stages.All(stage => (stage.IsProtected, stage.IsUnusable, stage.Status) == (stages[0].IsProtected, stages[0].IsUnusable, stages[0].Status));

        Words =
        [
            new ProjectWord(EntryNameSanitizer.Sanitize(project).Text),
            .. stages.Select((stage, at) => new StageWord(stage, EndsLine: at == stages.Count - 1, SaysStatus: !shared || at == stages.Count - 1)),
        ];
    }

    /// <summary>The line's words in order, which wrap where the row has no room for them all: a <see cref="ProjectWord"/>, then each <see cref="StageWord"/>.</summary>
    internal IReadOnlyList<object> Words { get; }
}
