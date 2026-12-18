using Keypaste.Core;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>One kind a "Kind is" condition can name: Core's name for it and the app's label.</summary>
internal sealed record SmartKindChoice(string Kind, string Label)
{
    internal static IReadOnlyList<SmartKindChoice> All =>
        [.. SmartGroups.Kinds.Select(kind => new SmartKindChoice(kind, EntryKinds.ChoiceLabel(Enum.Parse<EntryKind>(kind))))];

    public override string ToString() => Label;
}
