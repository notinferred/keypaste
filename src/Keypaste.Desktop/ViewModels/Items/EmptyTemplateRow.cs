namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One of the item's kind's own fields the item does not hold yet: an empty row Edit fills.</summary>
internal sealed partial class EmptyTemplateRow(string name) : ObservableObject
{
    /// <summary>The field's name, as its template names it.</summary>
    internal string Name { get; } = name;

    /// <summary>Its editor while the person fills it in, or null while it shows empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEdited), nameof(IsShown))]
    internal partial EditedFieldRow? Editor { get; set; }

    internal bool IsEdited => Editor is not null;

    internal bool IsShown => Editor is null;
}
