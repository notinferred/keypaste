namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>One of an item's fields the Share sheet offers, checked to go in the link.</summary>
/// <param name="Name">The field's name as a share names it: <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's.</param>
/// <param name="Label">The field's name as a person reads it.</param>
internal sealed partial class ShareFieldChoice(string Name, string Label) : ObservableObject
{
    internal string Name { get; } = Name;

    internal string Label { get; } = Label;

    /// <summary>Whether the link carries it.</summary>
    [ObservableProperty]
    internal partial bool IsChecked { get; set; } = true;
}
