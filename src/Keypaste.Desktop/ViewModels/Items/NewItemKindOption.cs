using System.Windows.Input;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One kind as the menu of New item's icon shows it, with its icon, or a check on the kind it has, and what switches to it.</summary>
internal sealed record NewItemKindOption(string Label, string Icon, ItemTemplate Template, ICommand Command) : IMenuChoice
{
    public object Parameter => Template;
}
